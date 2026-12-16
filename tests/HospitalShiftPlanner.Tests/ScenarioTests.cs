using System.Diagnostics;
using HospitalShiftPlanner.Models;
using HospitalShiftPlanner.Solver;
using HospitalShiftPlanner.Utils;

namespace HospitalShiftPlanner.Tests;

public static class ScenarioTests
{
    private static string ScenariosDir => Path.Combine(ProjectPaths.FindProjectRoot(), "config", "scenarios");

    private static HospitalConfig LoadScenario(string filename)
    {
        return ConfigLoader.LoadFromFile(Path.Combine(ScenariosDir, filename));
    }

    internal static (EngineStatus Status, List<ScheduleResult> Results) RunEngineUntilDone(HospitalConfig config, string logsDir, double timeoutSeconds = 15.0)
    {
        using var engine = new SchedulerEngine(logsDir);
        engine.Start(config);
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < timeoutSeconds)
        {
            var status = engine.GetStatus();
            if (status.State is "FINISHED" or "TIMEOUT" or "STOPPED" or "ERROR")
            {
                return (status, engine.GetResults());
            }
            Thread.Sleep(15);
        }
        throw new Exception($"Výpočet neskončil v časovém limitu {timeoutSeconds} s.");
    }

    private static string ScheduleSignature(ScheduleResult result)
    {
        return string.Join("|", result.Assignments.Select(a => $"{string.Join(",", a.Day)}/{string.Join(",", a.Night)}"));
    }

    private static void AssertValidSchedule(HospitalConfig config, ScheduleResult result)
    {
        AssertEx.Equal(config.DaysCount, result.Assignments.Count);
        var doctorMap = config.Doctors.ToDictionary(d => d.Name, StringComparer.Ordinal);
        var totalCounts = config.Doctors.ToDictionary(d => d.Name, _ => 0, StringComparer.Ordinal);
        var dayCountsWeek = new Dictionary<(string, int), int>();
        var nightCountsWeek = new Dictionary<(string, int), int>();
        var totalCountsWeek = new Dictionary<(string, int), int>();
        var workedDays = config.Doctors.ToDictionary(d => d.Name, _ => new List<int>(), StringComparer.Ordinal);
        var workedNights = config.Doctors.ToDictionary(d => d.Name, _ => new List<int>(), StringComparer.Ordinal);

        int expectedPref = 0;
        var prevNightSet = new HashSet<string>(StringComparer.Ordinal);

        for (int dayIdx = 0; dayIdx < config.DaysCount; dayIdx++)
        {
            var entry = result.Assignments[dayIdx];
            var dayDocs = entry.Day;
            var nightDocs = entry.Night;

            AssertEx.Equal(config.GetRequiredDoctors(dayIdx, ShiftConstants.ShiftDay), dayDocs.Count);
            AssertEx.Equal(config.GetRequiredDoctors(dayIdx, ShiftConstants.ShiftNight), nightDocs.Count);
            AssertEx.Equal(dayDocs.Count, new HashSet<string>(dayDocs).Count);
            AssertEx.Equal(nightDocs.Count, new HashSet<string>(nightDocs).Count);

            var daySet = new HashSet<string>(dayDocs, StringComparer.Ordinal);
            var nightSet = new HashSet<string>(nightDocs, StringComparer.Ordinal);

            if (config.MaxOneShiftPerDay)
                AssertEx.False(daySet.Overlaps(nightSet), $"Lékař slouží denní i noční v den {dayIdx}");
            if (config.ForbidDayAfterNight && dayIdx > 0)
                AssertEx.False(daySet.Overlaps(prevNightSet), $"Lékař slouží denní po noční v den {dayIdx}");

            int weekday = config.GetWeekday(dayIdx);
            int weekIdx = dayIdx / 7;

            foreach (var (shiftType, assigned) in new[] { (ShiftConstants.ShiftDay, dayDocs), (ShiftConstants.ShiftNight, nightDocs) })
            {
                foreach (var name in assigned)
                {
                    AssertEx.True(doctorMap.ContainsKey(name));
                    var doc = doctorMap[name];
                    string slotState = doc.GetSlotState(dayIdx, shiftType);
                    AssertEx.NotEqual(ShiftConstants.StateUnavailable, slotState);
                    if (slotState == ShiftConstants.StatePreferred) expectedPref++;

                    totalCounts[name]++;
                    totalCountsWeek[(name, weekIdx)] = totalCountsWeek.GetValueOrDefault((name, weekIdx)) + 1;
                    if (shiftType == ShiftConstants.ShiftDay)
                        dayCountsWeek[(name, weekIdx)] = dayCountsWeek.GetValueOrDefault((name, weekIdx)) + 1;
                    else
                    {
                        nightCountsWeek[(name, weekIdx)] = nightCountsWeek.GetValueOrDefault((name, weekIdx)) + 1;
                        workedNights[name].Add(dayIdx);
                    }
                    if (workedDays[name].Count == 0 || workedDays[name][^1] != dayIdx)
                        workedDays[name].Add(dayIdx);
                }

                foreach (var qreq in config.QualificationRequirements)
                {
                    if (!qreq.AppliesToShift(shiftType)) continue;
                    int matched = assigned.Count(n => doctorMap[n].HasQualification(qreq.Qualification));
                    AssertEx.GreaterOrEqual(matched, qreq.MinCount);
                }

                var assignedSet = new HashSet<string>(assigned, StringComparer.Ordinal);
                foreach (var rule in config.PairRules)
                {
                    if (!rule.AppliesOnWeekday(weekday)) continue;
                    if (!assignedSet.Contains(rule.DoctorA)) continue;
                    if (rule.RuleType == ConfigConstants.RuleNeverTogether)
                    {
                        foreach (var target in rule.TargetDoctors)
                            AssertEx.False(assignedSet.Contains(target));
                    }
                    else if (rule.RuleType == ConfigConstants.RuleTogetherWithAny)
                    {
                        AssertEx.True(rule.TargetDoctors.Any(t => assignedSet.Contains(t)));
                    }
                }
            }
            prevNightSet = nightSet;
        }

        AssertEx.Equal(expectedPref, result.PreferenceScore);
        int fullWeeks = config.DaysCount / 7;
        foreach (var doctor in config.Doctors)
        {
            string name = doctor.Name;
            AssertEx.GreaterOrEqual(totalCounts[name], doctor.MinShiftsTotal);
            if (doctor.MaxShiftsTotal.HasValue)
                AssertEx.LessOrEqual(totalCounts[name], doctor.MaxShiftsTotal.Value);

            for (int w = 0; w < fullWeeks; w++)
            {
                int wTot = totalCountsWeek.GetValueOrDefault((name, w));
                int wDay = dayCountsWeek.GetValueOrDefault((name, w));
                int wNight = nightCountsWeek.GetValueOrDefault((name, w));
                AssertEx.GreaterOrEqual(wTot, doctor.MinShiftsPerWeek);
                if (doctor.MaxShiftsPerWeek.HasValue)
                    AssertEx.LessOrEqual(wTot, doctor.MaxShiftsPerWeek.Value);
                AssertEx.GreaterOrEqual(wDay, doctor.MinDayShiftsPerWeek);
                AssertEx.GreaterOrEqual(wNight, doctor.MinNightShiftsPerWeek);
            }

            if (doctor.MaxConsecutiveDays.HasValue)
            {
                int streak = 0, prev = -2;
                foreach (int d in workedDays[name])
                {
                    streak = (d == prev + 1) ? streak + 1 : 1;
                    AssertEx.LessOrEqual(streak, doctor.MaxConsecutiveDays.Value);
                    prev = d;
                }
            }

            if (doctor.MaxConsecutiveNights.HasValue)
            {
                int streak = 0, prev = -2;
                foreach (int d in workedNights[name])
                {
                    streak = (d == prev + 1) ? streak + 1 : 1;
                    AssertEx.LessOrEqual(streak, doctor.MaxConsecutiveNights.Value);
                    prev = d;
                }
            }
        }
    }

    private static string CreateTempLogsDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "hsp_cs_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void TestVo1SimplePlanning()
    {
        string logsDir = CreateTempLogsDir();
        try
        {
            var config = LoadScenario("vo1_jednoduchy.json");
            AssertEx.Equal(0, new RuleValidator(config).ValidateConfiguration().Count);

            var (status, results) = RunEngineUntilDone(config, logsDir);
            AssertEx.Equal("FINISHED", status.State);
            AssertEx.Equal(4L, status.FoundCount);
            AssertEx.Equal(4, results.Count);

            var parallelSigs = results.Select(ScheduleSignature).ToHashSet();
            AssertEx.Equal(4, parallelSigs.Count);

            var (singleTotal, singleResults) = SchedulerEngine.SolveSingleProcess(config);
            AssertEx.Equal(4L, singleTotal);
            AssertEx.True(parallelSigs.SetEquals(singleResults.Select(ScheduleSignature)));
            foreach (var r in results) AssertValidSchedule(config, r);
        }
        finally { Directory.Delete(logsDir, true); }
    }

    public static void TestVt2AvailabilityParallelParityAndRules()
    {
        string logsDir = CreateTempLogsDir();
        try
        {
            var fullConfig = LoadScenario("vt2_dostupnost.json");
            AssertEx.Equal(0, new RuleValidator(fullConfig).ValidateConfiguration().Count);

            // 4-day parity check (7,612 schedules)
            var cfg4d = fullConfig.Clone();
            cfg4d.DaysCount = 4;
            cfg4d.WorkerCount = 4;
            cfg4d.SearchMode = ConfigConstants.ModeUnlimited;
            foreach (var d in cfg4d.Doctors) d.EnsureDays(4);

            var (st4d, res4d) = RunEngineUntilDone(cfg4d, logsDir);
            var (single4d, _) = SchedulerEngine.SolveSingleProcess(cfg4d);
            AssertEx.Equal("FINISHED", st4d.State);
            AssertEx.Equal(7612L, single4d);
            AssertEx.Equal(7612L, st4d.FoundCount);
            AssertEx.Equal(200, res4d.Count);
            AssertEx.Equal(200, res4d.Select(ScheduleSignature).Distinct().Count());
            foreach (var r in res4d) AssertValidSchedule(cfg4d, r);

            // Full 7-day VT2 UNLIMITED (4,066,278 schedules in < 2s, all browsable via compact storage!)
            var sw = Stopwatch.StartNew();
            using var engineFull = new SchedulerEngine(logsDir);
            engineFull.Start(fullConfig);
            EngineStatus stFull;
            var deadline = DateTime.UtcNow.AddSeconds(5.0);
            while (true)
            {
                stFull = engineFull.GetStatus();
                if (stFull.State is not ("RUNNING" or "PAUSED")) break;
                if (DateTime.UtcNow > deadline)
                {
                    engineFull.ShutdownImmediately();
                    throw new Exception("Vypršel čas čekání na dokončení VT2.");
                }
                Thread.Sleep(25);
            }
            sw.Stop();

            var resFull = engineFull.GetResults();
            long browsableFull = engineFull.GetBrowsableResultCount();
            var (singleFull, _) = SchedulerEngine.SolveSingleProcess(fullConfig);
            AssertEx.Less(sw.Elapsed.TotalSeconds, 3.0, $"VT2 trval příliš dlouho: {sw.Elapsed.TotalSeconds:F2} s");
            AssertEx.Equal("FINISHED", stFull.State);
            AssertEx.Equal(4066278L, singleFull);
            AssertEx.Equal(4066278L, stFull.FoundCount);
            AssertEx.Equal(4066278L, browsableFull);
            AssertEx.Equal(200, resFull.Count);
            AssertEx.Equal(200, resFull.Select(ScheduleSignature).Distinct().Count());
            foreach (var r in resFull) AssertValidSchedule(fullConfig, r);

            foreach (long idx in new[] { 0L, 199L, 200L, 2_000_000L, 4_066_277L })
            {
                var fetched = engineFull.GetResultAt(idx);
                AssertEx.True(fetched != null, $"GetResultAt({idx}) vrátil null");
                AssertValidSchedule(fullConfig, fetched!);
            }
            AssertEx.True(engineFull.GetResultAt(-1) == null);
            AssertEx.True(engineFull.GetResultAt(4_066_278L) == null);
        }
        finally { Directory.Delete(logsDir, true); }
    }

    public static void TestVu3QualificationsAndPairRules()
    {
        string logsDir = CreateTempLogsDir();
        try
        {
            var config = LoadScenario("vu3_chirurgie.json");
            AssertEx.Equal(0, new RuleValidator(config).ValidateConfiguration().Count);

            var (status, results) = RunEngineUntilDone(config, logsDir);
            AssertEx.Equal("FINISHED", status.State);
            AssertEx.Equal(10L, status.FoundCount);
            AssertEx.Equal(10, results.Count);
            AssertEx.Equal(10, results.Select(ScheduleSignature).Distinct().Count());
            foreach (var r in results) AssertValidSchedule(config, r);
        }
        finally { Directory.Delete(logsDir, true); }
    }

    public static void TestO4vFourWeeksWithinBudget()
    {
        string logsDir = CreateTempLogsDir();
        try
        {
            var config = LoadScenario("o4v_ctyri_tydny.json");
            var sw = Stopwatch.StartNew();
            var (status, results) = RunEngineUntilDone(config, logsDir);
            sw.Stop();

            AssertEx.Less(sw.Elapsed.TotalSeconds, 5.0);
            AssertEx.Equal("FINISHED", status.State);
            AssertEx.Equal(1L, status.FoundCount);
            AssertEx.Equal(1, results.Count);
            AssertValidSchedule(config, results[0]);
        }
        finally { Directory.Delete(logsDir, true); }
    }

    public static void TestR5xShortageWarningAndZeroSolutions()
    {
        string logsDir = CreateTempLogsDir();
        try
        {
            var config = LoadScenario("r5x_nedostatek.json");
            var warnings = new RuleValidator(config).ValidateConfiguration();
            AssertEx.Greater(warnings.Count, 0);
            AssertEx.True(warnings.Any(w => w.Contains("Pátek") || w.Contains("Den 5")));

            var (status, results) = RunEngineUntilDone(config, logsDir);
            AssertEx.Equal("FINISHED", status.State);
            AssertEx.Equal(0L, status.FoundCount);
            AssertEx.Equal(0, results.Count);
            AssertEx.Greater(status.Warnings.Count, 0);
        }
        finally { Directory.Delete(logsDir, true); }
    }

    public static void TestDefaultConfigValidAndSolvable()
    {
        string logsDir = CreateTempLogsDir();
        try
        {
            string defaultPath = Path.Combine(ProjectPaths.FindProjectRoot(), "config", "default_config.json");
            var config = ConfigLoader.LoadFromFile(defaultPath);
            AssertEx.Equal(0, new RuleValidator(config).ValidateConfiguration().Count);

            var (status, results) = RunEngineUntilDone(config, logsDir);
            AssertEx.Equal("FINISHED", status.State);
            AssertEx.Equal((long)config.SolutionLimit, status.FoundCount);
            AssertEx.Equal(config.SolutionLimit, results.Count);
            foreach (var r in results) AssertValidSchedule(config, r);
        }
        finally { Directory.Delete(logsDir, true); }
    }
}
