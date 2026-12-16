using System.Text.Json.Serialization;

namespace HospitalShiftPlanner.Models;

/// <summary>
/// Přiřazení lékařů v jednom dni (denní a noční směna).
/// </summary>
public class DayAssignment
{
    [JsonPropertyName("DAY")]
    public List<string> Day { get; set; } = new();

    [JsonPropertyName("NIGHT")]
    public List<string> Night { get; set; } = new();

    public DayAssignment Clone() => new()
    {
        Day = new List<string>(Day),
        Night = new List<string>(Night),
    };
}

/// <summary>
/// Souhrn počtu denních, nočních a celkových směn jednoho lékaře.
/// </summary>
public class DoctorShiftCounts
{
    [JsonPropertyName("DAY")]
    public int Day { get; set; }

    [JsonPropertyName("NIGHT")]
    public int Night { get; set; }

    [JsonPropertyName("TOTAL")]
    public int Total { get; set; }

    public DoctorShiftCounts Clone() => new() { Day = Day, Night = Night, Total = Total };
}

/// <summary>
/// Jeden kompletní platný rozpis směn za celé plánované období.
/// </summary>
public class ScheduleResult
{
    [JsonPropertyName("assignments")]
    public List<DayAssignment> Assignments { get; set; } = new();

    [JsonPropertyName("preference_score")]
    public int PreferenceScore { get; set; }

    [JsonPropertyName("doctor_counts")]
    public Dictionary<string, DoctorShiftCounts> DoctorCounts { get; set; } = new();

    public DoctorShiftCounts GetDoctorCounts(string doctorName)
    {
        if (DoctorCounts.TryGetValue(doctorName, out var counts))
        {
            return counts.Clone();
        }
        return new DoctorShiftCounts();
    }

    public int GetTotalShifts(string doctorName) => GetDoctorCounts(doctorName).Total;

    public ScheduleResult Clone() => new()
    {
        Assignments = Assignments.Select(a => a.Clone()).ToList(),
        PreferenceScore = PreferenceScore,
        DoctorCounts = DoctorCounts.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
    };
}

/// <summary>
/// Snímek stavu jednoho paralelního worker vlákna.
/// </summary>
public class WorkerStatus
{
    [JsonPropertyName("worker_id")]
    public int WorkerId { get; set; }

    [JsonPropertyName("thread_id")]
    public int ThreadId { get; set; }

    [JsonPropertyName("state")]
    public string State { get; set; } = "IDLE";

    [JsonPropertyName("task_id")]
    public int TaskId { get; set; } = -1;

    [JsonPropertyName("explored_branches")]
    public long ExploredBranches { get; set; }

    [JsonPropertyName("found_count")]
    public long FoundCount { get; set; }
}

/// <summary>
/// Snímek celkového stavu paralelního výpočetního jádra.
/// </summary>
public class EngineStatus
{
    [JsonPropertyName("state")]
    public string State { get; set; } = "IDLE";

    [JsonPropertyName("elapsed_seconds")]
    public double ElapsedSeconds { get; set; }

    [JsonPropertyName("found_count")]
    public long FoundCount { get; set; }

    [JsonPropertyName("explored_branches")]
    public long ExploredBranches { get; set; }

    [JsonPropertyName("total_tasks")]
    public int TotalTasks { get; set; }

    [JsonPropertyName("completed_tasks")]
    public int CompletedTasks { get; set; }

    [JsonPropertyName("worker_statuses")]
    public List<WorkerStatus> WorkerStatuses { get; set; } = new();

    [JsonPropertyName("warnings")]
    public List<string> Warnings { get; set; } = new();

    [JsonPropertyName("error_message")]
    public string ErrorMessage { get; set; } = string.Empty;

    [JsonPropertyName("log_file_path")]
    public string LogFilePath { get; set; } = string.Empty;
}
