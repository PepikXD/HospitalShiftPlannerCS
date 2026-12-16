using System.Diagnostics;
using HospitalShiftPlanner.Models;
using HospitalShiftPlanner.Solver;
using HospitalShiftPlanner.Utils;

namespace HospitalShiftPlanner.Tests;

public static class EngineControlTests
{
    private static string ScenariosDir => Path.Combine(ProjectPaths.FindProjectRoot(), "config", "scenarios");

    private static HospitalConfig LoadScenario(string filename)
    {
        return ConfigLoader.LoadFromFile(Path.Combine(ScenariosDir, filename));
    }

    private static string CreateTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "hsp_cs_ctrl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TestEngineStartsIdle()
    {
        string dir = CreateTempDir();
        try
        {
            using var engine = new SchedulerEngine(dir);
            var st = engine.GetStatus();
            AssertEx.Equal("IDLE", st.State);
            AssertEx.Equal(0L, st.FoundCount);
            AssertEx.Equal(0, st.TotalTasks);
            AssertEx.Equal(0, engine.GetResults().Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void TestPauseAndResume()
    {
        string dir = CreateTempDir();
        try
        {
            var config = LoadScenario("o4v_ctyri_tydny.json");
            config.WorkerCount = 2;
            config.SearchMode = ConfigConstants.ModeUnlimited;

            using var engine = new SchedulerEngine(dir);
            engine.Start(config);

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 5.0)
            {
                var st = engine.GetStatus();
                if (st.State == "RUNNING" && st.ExploredBranches > 0) break;
                Thread.Sleep(20);
            }
            AssertEx.Equal("RUNNING", engine.GetStatus().State);

            engine.Pause();
            AssertEx.Equal("PAUSED", engine.GetStatus().State);
            Thread.Sleep(200);
            var snapA = engine.GetStatus();
            Thread.Sleep(250);
            var snapB = engine.GetStatus();
            AssertEx.Equal("PAUSED", snapB.State);
            AssertEx.Equal(snapA.ExploredBranches, snapB.ExploredBranches);
            AssertEx.Equal(snapA.FoundCount, snapB.FoundCount);

            engine.Resume();
            AssertEx.Equal("RUNNING", engine.GetStatus().State);
            bool progressed = false;
            var resSw = Stopwatch.StartNew();
            while (resSw.Elapsed.TotalSeconds < 5.0)
            {
                var now = engine.GetStatus();
                if (now.ExploredBranches > snapB.ExploredBranches || now.FoundCount > snapB.FoundCount)
                {
                    progressed = true;
                    break;
                }
                Thread.Sleep(30);
            }
            AssertEx.True(progressed, "Výpočet se po Resume() neobnovil.");
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void TestRestartWithUpdatedConfig()
    {
        string dir = CreateTempDir();
        try
        {
            var longCfg = LoadScenario("o4v_ctyri_tydny.json");
            longCfg.WorkerCount = 2;
            longCfg.SearchMode = ConfigConstants.ModeUnlimited;

            var shortCfg = LoadScenario("vo1_jednoduchy.json");
            shortCfg.WorkerCount = 2;
            shortCfg.SearchMode = ConfigConstants.ModeUnlimited;

            using var engine = new SchedulerEngine(dir);
            engine.Start(longCfg);
            Thread.Sleep(150);
            engine.Restart(shortCfg);

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 5.0)
            {
                if (engine.GetStatus().State == "FINISHED") break;
                Thread.Sleep(20);
            }

            var finalSt = engine.GetStatus();
            var results = engine.GetResults();
            AssertEx.Equal("FINISHED", finalSt.State);
            AssertEx.Equal(4L, finalSt.FoundCount);
            AssertEx.Equal(4, results.Count);
            AssertEx.Equal(2, results[0].Assignments.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void TestModeTimeout()
    {
        string dir = CreateTempDir();
        try
        {
            var config = LoadScenario("o4v_ctyri_tydny.json");
            config.WorkerCount = 2;
            config.SearchMode = ConfigConstants.ModeTimeout;
            config.TimeoutSeconds = 0.8;

            using var engine = new SchedulerEngine(dir);
            engine.Start(config);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 6.0)
            {
                var st = engine.GetStatus();
                if (st.State is "TIMEOUT" or "FINISHED" or "ERROR" or "STOPPED") break;
                Thread.Sleep(30);
            }

            var finalSt = engine.GetStatus();
            AssertEx.Equal("TIMEOUT", finalSt.State);
            AssertEx.GreaterOrEqual(finalSt.ElapsedSeconds, 0.6);
            AssertEx.Less(finalSt.ElapsedSeconds, 4.0);
            AssertEx.Greater(finalSt.FoundCount, 0);
            AssertEx.Greater(engine.GetResults().Count, 0);
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void TestShutdownImmediately()
    {
        string dir = CreateTempDir();
        try
        {
            var config = LoadScenario("o4v_ctyri_tydny.json");
            config.WorkerCount = 4;
            config.SearchMode = ConfigConstants.ModeUnlimited;

            using var engine = new SchedulerEngine(dir);
            engine.Start(config);
            Thread.Sleep(150);
            string logPath = engine.GetStatus().LogFilePath;

            engine.ShutdownImmediately();
            AssertEx.Equal("STOPPED", engine.GetStatus().State);

            var analysis = ActivityLogger.AnalyzeLogFile(logPath);
            AssertEx.True(analysis.RunAborted);
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void TestActivityLoggerPostCrash()
    {
        string dir = CreateTempDir();
        try
        {
            string logPath = ActivityLogger.CreateLogPath(dir, "crash_sim");
            ActivityLogger.WriteEvent(logPath, null, "RUN_STARTED", "engine", new Dictionary<string, object?> { ["days_count"] = 7 });
            ActivityLogger.WriteEvent(logPath, null, "WORKER_STARTED", "worker-0", new Dictionary<string, object?> { ["worker_id"] = 0 });
            ActivityLogger.WriteEvent(logPath, null, "TASK_CLAIMED", "worker-0", new Dictionary<string, object?> { ["task_id"] = 0 });
            ActivityLogger.WriteEvent(logPath, null, "TASK_FINISHED", "worker-0", new Dictionary<string, object?> { ["task_id"] = 0 });
            ActivityLogger.WriteEvent(logPath, null, "TASK_CLAIMED", "worker-0", new Dictionary<string, object?> { ["task_id"] = 1 });
            ActivityLogger.WriteEvent(logPath, null, "TASK_CLAIMED", "worker-1", new Dictionary<string, object?> { ["task_id"] = 2 });
            File.AppendAllText(logPath, "{\"timestamp\": \"2026-12-16T12:00:00\", \"event_type\": \"SOLU");

            var analysis = ActivityLogger.AnalyzeLogFile(logPath);
            AssertEx.Equal("RUN_STARTED", analysis.RunStatus);
            AssertEx.Equal(2, analysis.InterruptedTasks.Count);
            AssertEx.Equal(1, analysis.InterruptedTasks[0]);
            AssertEx.Equal(2, analysis.InterruptedTasks[1]);
            AssertEx.Equal(1, analysis.MalformedLines);
            AssertEx.True(analysis.HasTruncatedTail);
            AssertEx.True(analysis.IsCrashSuspected);
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void TestTwoConcurrentEngines()
    {
        string dir = CreateTempDir();
        try
        {
            var cfgA = LoadScenario("vo1_jednoduchy.json");
            cfgA.WorkerCount = 2;

            var cfgB = LoadScenario("vu3_chirurgie.json");
            cfgB.WorkerCount = 2;
            cfgB.SearchMode = ConfigConstants.ModeLimit;
            cfgB.SolutionLimit = 5;

            using var engA = new SchedulerEngine(dir);
            using var engB = new SchedulerEngine(dir);
            engA.Start(cfgA);
            engB.Start(cfgB);

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 10.0)
            {
                if (engA.GetStatus().State == "FINISHED" && engB.GetStatus().State == "FINISHED") break;
                Thread.Sleep(20);
            }

            var sa = engA.GetStatus();
            var sb = engB.GetStatus();
            AssertEx.Equal("FINISHED", sa.State);
            AssertEx.Equal("FINISHED", sb.State);
            AssertEx.NotEqual(sa.LogFilePath, sb.LogFilePath);
            AssertEx.Equal(4L, sa.FoundCount);
            AssertEx.Equal(5L, sb.FoundCount);
            AssertEx.Equal(4, engA.GetResults().Count);
            AssertEx.Equal(5, engB.GetResults().Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    public static void TestDoctorProfileStore()
    {
        string dir = CreateTempDir();
        try
        {
            string storePath = Path.Combine(dir, "doctor_profiles.json");
            var store = new DoctorProfileStore(storePath);

            var cyril = new Doctor("Cyril")
            {
                Qualifications = new List<string> { "chirurgie", "intenzivní medicína" },
                MinShiftsTotal = 2,
                MaxShiftsTotal = 6,
                MinShiftsPerWeek = 1,
                MaxShiftsPerWeek = 3,
                MinNightShiftsPerWeek = 1,
                MaxConsecutiveDays = 4,
                MaxConsecutiveNights = 2,
            };
            cyril.EnsureDays(7);
            cyril.SetSlotState(0, ShiftConstants.ShiftDay, ShiftConstants.StateUnavailable);
            cyril.SetSlotState(1, ShiftConstants.ShiftDay, ShiftConstants.StateUnavailable);
            cyril.SetSlotState(4, ShiftConstants.ShiftNight, ShiftConstants.StatePreferred);

            store.SaveDoctorProfile(cyril, startWeekday: 0);
            var names = store.ListSavedDoctorNames();
            AssertEx.Equal(1, names.Count);
            AssertEx.Equal("Cyril", names[0]);

            var reloaded = store.LoadDoctorForPeriod("Cyril", daysCount: 14, startWeekday: 2);
            AssertEx.NotNull(reloaded);
            AssertEx.Equal(14, reloaded!.ScheduleGrid.Count);
            AssertEx.Equal(ShiftConstants.StatePreferred, reloaded.GetSlotState(2, ShiftConstants.ShiftNight));
            AssertEx.Equal(ShiftConstants.StatePreferred, reloaded.GetSlotState(9, ShiftConstants.ShiftNight));
            AssertEx.Equal(ShiftConstants.StateUnavailable, reloaded.GetSlotState(5, ShiftConstants.ShiftDay));
            AssertEx.Equal(ShiftConstants.StateUnavailable, reloaded.GetSlotState(6, ShiftConstants.ShiftDay));
            AssertEx.Equal(ShiftConstants.StateAvailable, reloaded.GetSlotState(0, ShiftConstants.ShiftDay));

            var newCfg = new HospitalConfig
            {
                DaysCount = 14,
                StartWeekday = 2,
                Doctors = new List<Doctor> { new("Cyril"), new("Nový") },
            };
            newCfg.Normalize();
            AssertEx.Equal(1, store.ApplyRememberedProfiles(newCfg));
            AssertEx.Equal(ShiftConstants.StateUnavailable, newCfg.GetDoctorByName("Cyril")!.GetSlotState(5, ShiftConstants.ShiftDay));
            AssertEx.Equal(ShiftConstants.StateAvailable, newCfg.GetDoctorByName("Nový")!.GetSlotState(5, ShiftConstants.ShiftDay));

            AssertEx.True(store.DeleteDoctorProfile("Cyril"));
            AssertEx.Equal(0, store.ListSavedDoctorNames().Count);
        }
        finally { Directory.Delete(dir, true); }
    }
}
