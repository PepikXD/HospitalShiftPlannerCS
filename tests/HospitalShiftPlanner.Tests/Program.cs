using System.Diagnostics;

namespace HospitalShiftPlanner.Tests;

public static class AssertEx
{
    public static void True(bool condition, string message = "Expected true.")
    {
        if (!condition) throw new Exception(message);
    }

    public static void False(bool condition, string message = "Expected false.")
    {
        if (condition) throw new Exception(message);
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new Exception(message ?? $"Expected '{expected}', but got '{actual}'.");
        }
    }

    public static void NotEqual<T>(T notExpected, T actual, string? message = null)
    {
        if (EqualityComparer<T>.Default.Equals(notExpected, actual))
        {
            throw new Exception(message ?? $"Expected value different from '{notExpected}'.");
        }
    }

    public static void Greater(long actual, long bound, string? message = null)
    {
        if (!(actual > bound)) throw new Exception(message ?? $"Expected {actual} > {bound}.");
    }

    public static void GreaterOrEqual(double actual, double bound, string? message = null)
    {
        if (!(actual >= bound)) throw new Exception(message ?? $"Expected {actual} >= {bound}.");
    }

    public static void Less(double actual, double bound, string? message = null)
    {
        if (!(actual < bound)) throw new Exception(message ?? $"Expected {actual} < {bound}.");
    }

    public static void LessOrEqual(int actual, int bound, string? message = null)
    {
        if (!(actual <= bound)) throw new Exception(message ?? $"Expected {actual} <= {bound}.");
    }

    public static void NotNull(object? value, string message = "Expected non-null value.")
    {
        if (value == null) throw new Exception(message);
    }
}

public class Program
{
    public static int Main()
    {
        var tests = new List<(string Name, Action Test)>
        {
            ("ScenarioTests.VO1_SimplePlanning", ScenarioTests.TestVo1SimplePlanning),
            ("ScenarioTests.VT2_AvailabilityParallelParityAndRules", ScenarioTests.TestVt2AvailabilityParallelParityAndRules),
            ("ScenarioTests.VU3_QualificationsAndPairRules", ScenarioTests.TestVu3QualificationsAndPairRules),
            ("ScenarioTests.O4V_FourWeeksWithinBudget", ScenarioTests.TestO4vFourWeeksWithinBudget),
            ("ScenarioTests.R5X_ShortageWarningAndZeroSolutions", ScenarioTests.TestR5xShortageWarningAndZeroSolutions),
            ("ScenarioTests.DefaultConfig_ValidAndSolvable", ScenarioTests.TestDefaultConfigValidAndSolvable),
            ("EngineControlTests.EngineStartsIdle", EngineControlTests.TestEngineStartsIdle),
            ("EngineControlTests.PauseAndResume", EngineControlTests.TestPauseAndResume),
            ("EngineControlTests.RestartWithUpdatedConfig", EngineControlTests.TestRestartWithUpdatedConfig),
            ("EngineControlTests.ModeTimeout", EngineControlTests.TestModeTimeout),
            ("EngineControlTests.ShutdownImmediatelyClean", EngineControlTests.TestShutdownImmediately),
            ("EngineControlTests.ActivityLoggerPostCrashInterruptedTasks", EngineControlTests.TestActivityLoggerPostCrash),
            ("EngineControlTests.TwoConcurrentEnginesWithoutLogCollision", EngineControlTests.TestTwoConcurrentEngines),
            ("EngineControlTests.DoctorProfileStoreSaveAndReload", EngineControlTests.TestDoctorProfileStore),
        };

        int passed = 0;
        int failed = 0;
        var totalSw = Stopwatch.StartNew();

        foreach (var (name, test) in tests)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                test();
                sw.Stop();
                Console.WriteLine($"[OK]   {name} ({sw.ElapsedMilliseconds} ms)");
                passed++;
            }
            catch (Exception ex)
            {
                sw.Stop();
                Console.Error.WriteLine($"[FAIL] {name} ({sw.ElapsedMilliseconds} ms): {ex.Message}");
                failed++;
            }
        }

        totalSw.Stop();
        Console.WriteLine("----------------------------------------------------------------------");
        Console.WriteLine($"Ran {tests.Count} tests in {totalSw.Elapsed.TotalSeconds:F3}s | Passed: {passed}, Failed: {failed}");
        return failed == 0 ? 0 : 1;
    }
}
