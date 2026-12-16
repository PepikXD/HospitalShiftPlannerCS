using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HospitalShiftPlanner.Models;
using HospitalShiftPlanner.Solver;
using HospitalShiftPlanner.Utils;

namespace HospitalShiftPlanner;

public class Program
{
    private static readonly (string Prefix, string Label)[] ScenarioOrder =
    {
        ("vo1", "VO1 - Jednoduché plánování"),
        ("vt2", "VT2 - Individuální dostupnost lékařů"),
        ("vu3", "VU3 - Kvalifikace a vztahy mezi lékaři"),
        ("o4v", "O4V - Změny v průběhu plánovaného období"),
        ("r5x", "R5X - Nedostatek personálu"),
    };

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--headless" or "-h" && i + 1 < args.Length && args[i] == "--headless")
            {
                return RunHeadless(args[i + 1]);
            }
            if (args[i] == "--help")
            {
                Console.WriteLine("Plánování směn v malé nemocnici (C# / .NET 8.0)");
                Console.WriteLine("Použití:");
                Console.WriteLine("  HospitalShiftPlanner                          Spustí webové UI dostupné z libovolného zařízení.");
                Console.WriteLine("  HospitalShiftPlanner --port 5080              Spustí webové UI na zvoleném portu.");
                Console.WriteLine("  HospitalShiftPlanner --headless <cesta.json>  Spustí řešič v konzolovém režimu.");
                return 0;
            }
        }

        int port = 5080;
        bool openBrowser = true;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedPort))
            {
                port = parsedPort;
            }
            if (args[i] == "--no-browser")
            {
                openBrowser = false;
            }
        }

        return RunWebApp(args, port, openBrowser);
    }

    public static int RunHeadless(string configPath)
    {
        string resolvedPath = configPath;
        if (!File.Exists(resolvedPath))
        {
            string candidate = Path.Combine(ProjectPaths.FindProjectRoot(), configPath);
            if (File.Exists(candidate))
            {
                resolvedPath = candidate;
            }
        }

        HospitalConfig config;
        try
        {
            config = ConfigLoader.LoadFromFile(resolvedPath);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Chyba při načítání konfigurace: {ex.Message}");
            return 1;
        }

        Console.WriteLine("=== Plánování směn (headless C# / .NET 8.0) ===");
        Console.WriteLine($"Oddělení: {config.HospitalName}");
        Console.WriteLine($"Období: {config.DaysCount} dnů | Lékařů: {config.Doctors.Count} | Režim: {config.SearchMode} | Workeři: {config.WorkerCount}");

        var validator = new RuleValidator(config);
        var warnings = validator.ValidateConfiguration();
        if (warnings.Count > 0)
        {
            Console.WriteLine("Předběžná kontrola (varování):");
            foreach (var w in warnings) Console.WriteLine($"  - {w}");
        }
        else
        {
            Console.WriteLine("Předběžná kontrola: bez varování.");
        }

        using var engine = new SchedulerEngine();
        engine.Start(config);
        var status = engine.GetStatus();
        while (status.State is "RUNNING" or "PAUSED")
        {
            Thread.Sleep(25);
            status = engine.GetStatus();
        }

        var results = engine.GetResults();
        Console.WriteLine($"Stav výpočtu: {status.State} ({status.ElapsedSeconds:F2} s)");
        Console.WriteLine($"Nalezeno rozpisů celkem: {status.FoundCount}");
        if (status.FoundCount > results.Count)
        {
            Console.WriteLine($"Uložených vzorků rozpisů: {results.Count}");
        }

        if (results.Count > 0)
        {
            var first = results[0];
            Console.WriteLine($"První nalezený rozpis (skóre preferencí: {first.PreferenceScore}):");
            for (int dayIdx = 0; dayIdx < first.Assignments.Count; dayIdx++)
            {
                string weekday = ShiftConstants.WeekdayNamesCs[config.GetWeekday(dayIdx)];
                string dayList = first.Assignments[dayIdx].Day.Count > 0 ? string.Join(", ", first.Assignments[dayIdx].Day) : "-";
                string nightList = first.Assignments[dayIdx].Night.Count > 0 ? string.Join(", ", first.Assignments[dayIdx].Night) : "-";
                Console.WriteLine($"  Den {dayIdx + 1} ({weekday}): Denní=[{dayList}] | Noční=[{nightList}]");
            }

            Console.WriteLine("Souhrn směn podle lékařů (1. rozpis):");
            foreach (var doctor in config.Doctors)
            {
                var counts = first.GetDoctorCounts(doctor.Name);
                Console.WriteLine($"  - {doctor.Name}: Denní={counts.Day}, Noční={counts.Night}, Celkem={counts.Total}");
            }
        }
        else
        {
            Console.WriteLine("Nebyl nalezen žádný platný rozpis.");
        }

        return 0;
    }

    private static int RunWebApp(string[] args, int port, bool openBrowser)
    {
        string projectRoot = ProjectPaths.FindProjectRoot();
        string scenariosDir = Path.Combine(projectRoot, "config", "scenarios");
        string defaultConfigPath = Path.Combine(projectRoot, "config", "default_config.json");
        string logsDir = Path.Combine(projectRoot, "logs");

        var engine = new SchedulerEngine(logsDir);
        var profileStore = new DoctorProfileStore(Path.Combine(projectRoot, "data", "doctor_profiles.json"));
        HospitalConfig currentConfig = File.Exists(defaultConfigPath)
            ? ConfigLoader.LoadFromFile(defaultConfigPath)
            : new HospitalConfig();
        object configLock = new();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            WebRootPath = Path.Combine(projectRoot, "src", "HospitalShiftPlanner", "wwwroot"),
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

        var app = builder.Build();
        app.UseDefaultFiles();
        app.UseStaticFiles();

        List<(string Id, string Label, string FullPath)> ListScenarios()
        {
            var list = new List<(string, string, string)>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(scenariosDir))
            {
                var files = Directory.GetFiles(scenariosDir, "*.json").OrderBy(f => Path.GetFileName(f)).ToList();
                foreach (var (prefix, label) in ScenarioOrder)
                {
                    foreach (var f in files)
                    {
                        string name = Path.GetFileName(f);
                        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && used.Add(f))
                        {
                            list.Add((name, label, f));
                        }
                    }
                }
                foreach (var f in files)
                {
                    if (used.Add(f))
                    {
                        list.Add((Path.GetFileName(f), Path.GetFileName(f), f));
                    }
                }
            }
            if (File.Exists(defaultConfigPath))
            {
                list.Add(("default_config.json", "Výchozí konfigurace", defaultConfigPath));
            }
            return list;
        }

        // --- Konfigurace a scénáře ---
        app.MapGet("/api/scenarios", () =>
        {
            var items = ListScenarios().Select(s => new { id = s.Id, label = s.Label });
            return Results.Json(items, ConfigLoader.PrettyJsonOptions);
        });

        app.MapGet("/api/scenarios/{id}", (string id) =>
        {
            var match = ListScenarios().FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(match.FullPath))
            {
                return Results.NotFound(new { error = $"Scénář '{id}' nebyl nalezen." });
            }
            var cfg = ConfigLoader.LoadFromFile(match.FullPath);
            lock (configLock) { currentConfig = cfg.Clone(); }
            var warnings = new RuleValidator(cfg).ValidateConfiguration();
            return Results.Json(new { config = cfg, warnings }, ConfigLoader.PrettyJsonOptions);
        });

        app.MapGet("/api/config", () =>
        {
            HospitalConfig snap;
            lock (configLock) { snap = currentConfig.Clone(); }
            var warnings = new RuleValidator(snap).ValidateConfiguration();
            return Results.Json(new { config = snap, warnings }, ConfigLoader.PrettyJsonOptions);
        });

        app.MapPost("/api/validate", async (HttpRequest req) =>
        {
            try
            {
                using var reader = new StreamReader(req.Body, Encoding.UTF8);
                string body = await reader.ReadToEndAsync();
                var cfg = ConfigLoader.ParseFromJson(body);
                lock (configLock) { currentConfig = cfg.Clone(); }
                var warnings = new RuleValidator(cfg).ValidateConfiguration();
                return Results.Json(new { config = cfg, warnings }, ConfigLoader.PrettyJsonOptions);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // --- Ovládání řešiče ---
        app.MapPost("/api/solver/start", async (HttpRequest req) =>
        {
            try
            {
                using var reader = new StreamReader(req.Body, Encoding.UTF8);
                string body = await reader.ReadToEndAsync();
                bool autoRemember = req.Query["auto_remember"] != "false";
                var cfg = ConfigLoader.ParseFromJson(body);
                lock (configLock) { currentConfig = cfg.Clone(); }

                if (autoRemember)
                {
                    try { profileStore.SaveAllProfilesFromConfig(cfg); } catch { }
                }

                var warnings = new RuleValidator(cfg).ValidateConfiguration();
                engine.Start(cfg);
                return Results.Json(new { status = engine.GetStatus(), warnings }, ConfigLoader.PrettyJsonOptions);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/solver/restart", async (HttpRequest req) =>
        {
            try
            {
                using var reader = new StreamReader(req.Body, Encoding.UTF8);
                string body = await reader.ReadToEndAsync();
                bool autoRemember = req.Query["auto_remember"] != "false";
                var cfg = ConfigLoader.ParseFromJson(body);
                lock (configLock) { currentConfig = cfg.Clone(); }

                if (autoRemember)
                {
                    try { profileStore.SaveAllProfilesFromConfig(cfg); } catch { }
                }

                var warnings = new RuleValidator(cfg).ValidateConfiguration();
                engine.Restart(cfg);
                return Results.Json(new { status = engine.GetStatus(), warnings }, ConfigLoader.PrettyJsonOptions);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/solver/pause", () =>
        {
            engine.Pause();
            return Results.Json(engine.GetStatus(), ConfigLoader.PrettyJsonOptions);
        });

        app.MapPost("/api/solver/resume", () =>
        {
            engine.Resume();
            return Results.Json(engine.GetStatus(), ConfigLoader.PrettyJsonOptions);
        });

        app.MapPost("/api/solver/stop", () =>
        {
            engine.Stop();
            return Results.Json(engine.GetStatus(), ConfigLoader.PrettyJsonOptions);
        });

        app.MapGet("/api/solver/status", () => Results.Json(engine.GetStatus(), ConfigLoader.PrettyJsonOptions));

        app.MapGet("/api/solver/results", () =>
        {
            var status = engine.GetStatus();
            var results = engine.GetResults();
            HospitalConfig snap;
            lock (configLock) { snap = currentConfig.Clone(); }
            return Results.Json(new
            {
                total_found_count = status.FoundCount,
                stored_count = results.Count,
                config = snap,
                results,
            }, ConfigLoader.PrettyJsonOptions);
        });

        // --- Exporty JSON a HTML ---
        app.MapGet("/api/export/json", () =>
        {
            HospitalConfig snap;
            lock (configLock) { snap = currentConfig.Clone(); }
            string json = ConfigLoader.BuildResultsJson(snap, engine.GetResults());
            return Results.File(Encoding.UTF8.GetBytes(json), "application/json; charset=utf-8", "rozpisy_smen.json");
        });

        app.MapGet("/api/export/html", () =>
        {
            HospitalConfig snap;
            lock (configLock) { snap = currentConfig.Clone(); }
            string html = ConfigLoader.BuildResultsHtml(snap, engine.GetResults());
            return Results.File(Encoding.UTF8.GetBytes(html), "text/html; charset=utf-8", "rozpisy_smen.html");
        });

        // --- Paměť profilů lékařů ---
        app.MapGet("/api/profiles", () => Results.Json(profileStore.ListSavedDoctorNames(), ConfigLoader.PrettyJsonOptions));

        app.MapPost("/api/profiles/save-all", async (HttpRequest req) =>
        {
            try
            {
                using var reader = new StreamReader(req.Body, Encoding.UTF8);
                var cfg = ConfigLoader.ParseFromJson(await reader.ReadToEndAsync());
                int saved = profileStore.SaveAllProfilesFromConfig(cfg);
                return Results.Json(new { saved_count = saved, names = profileStore.ListSavedDoctorNames() }, ConfigLoader.PrettyJsonOptions);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/profiles/load", (string name, int days_count, int start_weekday) =>
        {
            var doc = profileStore.LoadDoctorForPeriod(name, Math.Max(1, days_count), start_weekday);
            if (doc == null)
            {
                return Results.NotFound(new { error = $"Profil lékaře '{name}' nebyl nalezen." });
            }
            return Results.Json(doc, ConfigLoader.PrettyJsonOptions);
        });

        app.MapDelete("/api/profiles/{name}", (string name) =>
        {
            bool deleted = profileStore.DeleteDoctorProfile(name);
            return Results.Json(new { deleted, names = profileStore.ListSavedDoctorNames() }, ConfigLoader.PrettyJsonOptions);
        });

        // --- Historie a analýza logů ---
        app.MapGet("/api/logs", () =>
        {
            var files = ActivityLogger.ListLogFiles(logsDir).Select(Path.GetFileName).ToList();
            return Results.Json(files, ConfigLoader.PrettyJsonOptions);
        });

        app.MapGet("/api/logs/{filename}", (string filename) =>
        {
            string safeName = Path.GetFileName(filename);
            string fullPath = Path.Combine(logsDir, safeName);
            if (!File.Exists(fullPath))
            {
                return Results.NotFound(new { error = $"Log '{safeName}' nebyl nalezen." });
            }
            var analysis = ActivityLogger.AnalyzeLogFile(fullPath);
            return Results.Json(analysis, ConfigLoader.PrettyJsonOptions);
        });

        app.Lifetime.ApplicationStopping.Register(() => engine.ShutdownImmediately());

        string url = $"http://localhost:{port}";
        Console.WriteLine($"Plánování směn v malé nemocnici (C# / .NET 8.0) běží na: {url}");
        Console.WriteLine("Otevřete tuto adresu v prohlížeči na počítači, tabletu nebo telefonu. Ukončení: Ctrl+C");

        if (openBrowser && !Console.IsInputRedirected)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch
            {
                // Na bezhlavém Linuxu bez prohlížeče nevadí.
            }
        }

        app.Run();
        engine.ShutdownImmediately();
        return 0;
    }
}
