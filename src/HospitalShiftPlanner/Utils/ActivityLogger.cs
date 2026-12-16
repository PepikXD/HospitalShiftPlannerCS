using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HospitalShiftPlanner.Utils;

/// <summary>
/// Statistiky jednoho workeru z analyzovaného JSONL logu.
/// </summary>
public class WorkerLogStats
{
    [JsonPropertyName("actor")]
    public string Actor { get; set; } = string.Empty;

    [JsonPropertyName("pid")]
    public int? Pid { get; set; }

    [JsonPropertyName("tasks_claimed")]
    public int TasksClaimed { get; set; }

    [JsonPropertyName("tasks_finished")]
    public int TasksFinished { get; set; }

    [JsonPropertyName("solutions_found")]
    public int SolutionsFound { get; set; }

    [JsonPropertyName("pauses")]
    public int Pauses { get; set; }

    [JsonPropertyName("resumes")]
    public int Resumes { get; set; }

    [JsonPropertyName("exited")]
    public bool Exited { get; set; }
}

/// <summary>
/// Výsledek analýzy JSONL deníku běhu včetně detekce přerušených úloh a poškozených řádků.
/// </summary>
public class LogAnalysisResult
{
    [JsonPropertyName("file_path")]
    public string FilePath { get; set; } = string.Empty;

    [JsonPropertyName("total_lines")]
    public int TotalLines { get; set; }

    [JsonPropertyName("valid_events_count")]
    public int ValidEventsCount { get; set; }

    [JsonPropertyName("malformed_lines")]
    public int MalformedLines { get; set; }

    [JsonPropertyName("has_truncated_tail")]
    public bool HasTruncatedTail { get; set; }

    [JsonPropertyName("run_started")]
    public bool RunStarted { get; set; }

    [JsonPropertyName("run_finished")]
    public bool RunFinished { get; set; }

    [JsonPropertyName("run_aborted")]
    public bool RunAborted { get; set; }

    [JsonPropertyName("run_status")]
    public string RunStatus { get; set; } = "UNKNOWN";

    [JsonPropertyName("is_crash_suspected")]
    public bool IsCrashSuspected { get; set; }

    [JsonPropertyName("started_at")]
    public string StartedAt { get; set; } = string.Empty;

    [JsonPropertyName("ended_at")]
    public string EndedAt { get; set; } = string.Empty;

    [JsonPropertyName("total_solutions_found")]
    public int TotalSolutionsFound { get; set; }

    [JsonPropertyName("workers")]
    public List<WorkerLogStats> Workers { get; set; } = new();

    [JsonPropertyName("interrupted_tasks")]
    public List<int> InterruptedTasks { get; set; } = new();

    [JsonPropertyName("events")]
    public List<Dictionary<string, object?>> Events { get; set; } = new();
}

/// <summary>
/// Strukturovaný JSONL deník událostí se zápisem na disk (fsync) a analýzou poruch.
/// </summary>
public static class ActivityLogger
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    public static string DefaultLogsDir()
    {
        return Path.Combine(ProjectPaths.FindProjectRoot(), "logs");
    }

    /// <summary>
    /// Atomicky rezervuje unikátní cestu k .jsonl log souboru pro jeden běh.
    /// </summary>
    public static string CreateLogPath(string? logsDir = null, string prefix = "run")
    {
        string targetDir = string.IsNullOrWhiteSpace(logsDir) ? DefaultLogsDir() : Path.GetFullPath(logsDir);
        Directory.CreateDirectory(targetDir);

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        int pid = Environment.ProcessId;
        string baseName = $"{prefix}_{timestamp}_pid{pid}";

        int counter = 0;
        while (true)
        {
            string fileName = counter == 0 ? $"{baseName}.jsonl" : $"{baseName}_{counter}.jsonl";
            string candidate = Path.Combine(targetDir, fileName);
            try
            {
                using var fs = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
                return candidate;
            }
            catch (IOException)
            {
                counter++;
            }
        }
    }

    /// <summary>
    /// Bezpečně zapíše jednu událost JSONL pod zámkem s volitelným fsync na disk.
    /// </summary>
    public static void WriteEvent(
        string? logPath,
        object? logLock,
        string eventType,
        string actor,
        Dictionary<string, object?>? details = null,
        bool sync = true)
    {
        if (string.IsNullOrWhiteSpace(logPath))
        {
            return;
        }

        var record = new Dictionary<string, object?>
        {
            ["timestamp"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"),
            ["pid"] = Environment.ProcessId,
            ["actor"] = actor,
            ["event_type"] = eventType,
            ["details"] = details ?? new Dictionary<string, object?>(),
        };
        string line = JsonSerializer.Serialize(record, JsonOptions) + "\n";
        byte[] bytes = Encoding.UTF8.GetBytes(line);

        void WriteAction()
        {
            string? parent = Path.GetDirectoryName(Path.GetFullPath(logPath));
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }
            using var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: sync);
        }

        if (logLock != null)
        {
            lock (logLock)
            {
                WriteAction();
            }
        }
        else
        {
            WriteAction();
        }
    }

    public static List<string> ListLogFiles(string? logsDir = null)
    {
        string targetDir = string.IsNullOrWhiteSpace(logsDir) ? DefaultLogsDir() : Path.GetFullPath(logsDir);
        if (!Directory.Exists(targetDir))
        {
            return new List<string>();
        }

        return Directory.GetFiles(targetDir, "*.jsonl")
            .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
            .ThenByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Analyzuje .jsonl deník událostí, toleruje useknutý konec souboru po pádu OS a detekuje přerušené úlohy.
    /// </summary>
    public static LogAnalysisResult AnalyzeLogFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException($"Soubor deníku událostí nebyl nalezen: {filePath}");
        }

        var rawLines = new List<string>();
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sr = new StreamReader(fs, Encoding.UTF8))
        {
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                rawLines.Add(line);
            }
        }
        var nonEmptyLines = rawLines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

        var result = new LogAnalysisResult
        {
            FilePath = filePath,
            TotalLines = nonEmptyLines.Count,
        };

        var workerStats = new Dictionary<string, WorkerLogStats>(StringComparer.Ordinal);
        var claimedOrder = new List<int>();
        var claimedSet = new HashSet<int>();
        var finishedTaskIds = new HashSet<int>();

        for (int i = 0; i < nonEmptyLines.Count; i++)
        {
            JsonDocument? doc = null;
            try
            {
                doc = JsonDocument.Parse(nonEmptyLines[i]);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException("Log line is not a JSON object.");
                }
            }
            catch
            {
                result.MalformedLines++;
                if (i == nonEmptyLines.Count - 1)
                {
                    result.HasTruncatedTail = true;
                }
                doc?.Dispose();
                continue;
            }

            using (doc)
            {
                var root = doc.RootElement;
                string eventType = root.TryGetProperty("event_type", out var etEl) ? (etEl.GetString() ?? "") : "";
                string actor = root.TryGetProperty("actor", out var acEl) ? (acEl.GetString() ?? "unknown") : "unknown";
                int? pid = root.TryGetProperty("pid", out var pidEl) && pidEl.ValueKind == JsonValueKind.Number && pidEl.TryGetInt32(out int p) ? p : null;
                string timestamp = root.TryGetProperty("timestamp", out var tsEl) ? (tsEl.GetString() ?? "") : "";

                var detailsDict = new Dictionary<string, object?>();
                if (root.TryGetProperty("details", out var detEl) && detEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in detEl.EnumerateObject())
                    {
                        detailsDict[prop.Name] = prop.Value.ValueKind switch
                        {
                            JsonValueKind.String => prop.Value.GetString(),
                            JsonValueKind.Number => prop.Value.TryGetInt64(out long l) ? (object)l : prop.Value.GetDouble(),
                            JsonValueKind.True => true,
                            JsonValueKind.False => false,
                            JsonValueKind.Null => null,
                            _ => prop.Value.GetRawText(),
                        };
                    }
                }

                result.Events.Add(new Dictionary<string, object?>
                {
                    ["timestamp"] = timestamp,
                    ["pid"] = pid,
                    ["actor"] = actor,
                    ["event_type"] = eventType,
                    ["details"] = detailsDict,
                });

                if (string.IsNullOrEmpty(result.StartedAt))
                {
                    result.StartedAt = timestamp;
                }
                result.EndedAt = timestamp;

                if (eventType == "RUN_STARTED")
                {
                    result.RunStarted = true;
                    result.StartedAt = timestamp;
                }
                else if (eventType == "RUN_FINISHED")
                {
                    result.RunFinished = true;
                    result.EndedAt = timestamp;
                }
                else if (eventType == "RUN_ABORTED")
                {
                    result.RunAborted = true;
                    result.EndedAt = timestamp;
                }

                if (eventType == "SOLUTION_FOUND")
                {
                    result.TotalSolutionsFound++;
                }

                bool isWorkerEvent = eventType is "WORKER_STARTED" or "TASK_CLAIMED" or "TASK_FINISHED" or "PAUSED" or "RESUMED" or "WORKER_EXITED";
                if (isWorkerEvent || (eventType == "SOLUTION_FOUND" && actor is not ("engine" or "scheduler" or "coordinator")))
                {
                    if (!workerStats.TryGetValue(actor, out var stats))
                    {
                        stats = new WorkerLogStats { Actor = actor, Pid = pid };
                        workerStats[actor] = stats;
                    }
                    if (pid.HasValue)
                    {
                        stats.Pid = pid;
                    }

                    switch (eventType)
                    {
                        case "TASK_CLAIMED": stats.TasksClaimed++; break;
                        case "TASK_FINISHED": stats.TasksFinished++; break;
                        case "SOLUTION_FOUND": stats.SolutionsFound++; break;
                        case "PAUSED": stats.Pauses++; break;
                        case "RESUMED": stats.Resumes++; break;
                        case "WORKER_EXITED": stats.Exited = true; break;
                    }
                }

                if (eventType == "TASK_CLAIMED" && detailsDict.TryGetValue("task_id", out var claimedObj) && claimedObj is long claimedLong)
                {
                    int taskId = (int)claimedLong;
                    if (claimedSet.Add(taskId))
                    {
                        claimedOrder.Add(taskId);
                    }
                }
                else if (eventType == "TASK_FINISHED" && detailsDict.TryGetValue("task_id", out var finObj) && finObj is long finLong)
                {
                    finishedTaskIds.Add((int)finLong);
                }
            }
        }

        result.ValidEventsCount = result.Events.Count;
        result.InterruptedTasks = claimedOrder.Where(id => !finishedTaskIds.Contains(id)).ToList();
        result.RunStatus = result.RunAborted ? "RUN_ABORTED"
            : result.RunFinished ? "RUN_FINISHED"
            : result.RunStarted ? "RUN_STARTED"
            : "UNKNOWN";
        result.IsCrashSuspected = (result.RunStarted && !result.RunFinished && !result.RunAborted)
            || result.InterruptedTasks.Count > 0
            || result.MalformedLines > 0;
        result.Workers = workerStats.Values.OrderBy(w => w.Actor, StringComparer.Ordinal).ToList();

        return result;
    }
}

/// <summary>
/// Pomocná třída pro vyhledání kořenové složky projektu (obsahující config/).
/// </summary>
public static class ProjectPaths
{
    public static string FindProjectRoot()
    {
        var candidates = new[]
        {
            Directory.GetCurrentDirectory(),
            AppContext.BaseDirectory,
        };

        foreach (var start in candidates)
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "config")))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
        }

        return Directory.GetCurrentDirectory();
    }
}
