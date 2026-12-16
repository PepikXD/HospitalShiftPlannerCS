using System.Text;
using Avalonia;
using HospitalShiftPlanner.Gui;
using HospitalShiftPlanner.Models;
using HospitalShiftPlanner.Solver;
using HospitalShiftPlanner.Utils;

namespace HospitalShiftPlanner;

public class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--headless" && i + 1 < args.Length)
            {
                return RunHeadless(args[i + 1]);
            }
            if (args[i] is "--help" or "-h")
            {
                Console.WriteLine("Plánování směn v malé nemocnici (C# / .NET 8.0 / Avalonia UI)");
                Console.WriteLine("Použití:");
                Console.WriteLine("  HospitalShiftPlanner                          Spustí nativní desktopovou aplikaci.");
                Console.WriteLine("  HospitalShiftPlanner --headless <cesta.json>  Spustí řešič v konzolovém režimu.");
                return 0;
            }
        }

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Chyba pri spousteni grafickeho rozhrani Avalonia:");
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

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
}
