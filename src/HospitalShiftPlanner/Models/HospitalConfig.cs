using System.Text.Json;
using System.Text.Json.Serialization;

namespace HospitalShiftPlanner.Models;

/// <summary>
/// Konstanty režimů hledání a typů pravidel.
/// </summary>
public static class ConfigConstants
{
    public const string ModeUnlimited = "UNLIMITED";
    public const string ModeLimit = "LIMIT";
    public const string ModeTimeout = "TIMEOUT";

    public const string RuleNeverTogether = "NEVER_TOGETHER";
    public const string RuleTogetherWithAny = "TOGETHER_WITH_ANY";

    public const string ScopeAlways = "ALWAYS";
    public const string ScopeWeekdays = "WEEKDAYS";
    public const string ScopeWeekends = "WEEKENDS";

    public const string ShiftScopeAll = "ALL";
}

/// <summary>
/// Párové pravidlo mezi lékaři na jedné směně.
/// </summary>
public class PairRule
{
    [JsonPropertyName("rule_type")]
    public string RuleType { get; set; } = ConfigConstants.RuleNeverTogether;

    [JsonPropertyName("doctor_a")]
    public string DoctorA { get; set; } = string.Empty;

    [JsonPropertyName("target_doctors")]
    public List<string> TargetDoctors { get; set; } = new();

    [JsonPropertyName("day_scope")]
    public string DayScope { get; set; } = ConfigConstants.ScopeAlways;

    public PairRule() { }

    public PairRule(string ruleType, string doctorA, IEnumerable<string> targetDoctors, string dayScope = ConfigConstants.ScopeAlways)
    {
        RuleType = ruleType;
        DoctorA = doctorA;
        TargetDoctors = targetDoctors.ToList();
        DayScope = dayScope;
        Normalize();
    }

    public void Normalize()
    {
        RuleType = (RuleType ?? string.Empty).Trim().ToUpperInvariant();
        if (RuleType != ConfigConstants.RuleNeverTogether && RuleType != ConfigConstants.RuleTogetherWithAny)
        {
            throw new ArgumentException($"Neplatný typ párového pravidla: {RuleType}");
        }

        DayScope = string.IsNullOrWhiteSpace(DayScope) ? ConfigConstants.ScopeAlways : DayScope.Trim().ToUpperInvariant();
        if (DayScope != ConfigConstants.ScopeAlways && DayScope != ConfigConstants.ScopeWeekdays && DayScope != ConfigConstants.ScopeWeekends)
        {
            throw new ArgumentException($"Neplatný rozsah dnů pravidla: {DayScope}");
        }

        DoctorA = (DoctorA ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(DoctorA))
        {
            throw new ArgumentException("Párové pravidlo musí obsahovat pole 'doctor_a'.");
        }

        TargetDoctors = (TargetDoctors ?? new List<string>())
            .Select(t => (t ?? string.Empty).Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .ToList();
    }

    public bool AppliesOnWeekday(int weekdayIndex)
    {
        int wd = ((weekdayIndex % 7) + 7) % 7;
        return DayScope switch
        {
            ConfigConstants.ScopeAlways => true,
            ConfigConstants.ScopeWeekdays => wd >= 0 && wd <= 4,
            ConfigConstants.ScopeWeekends => wd >= 5,
            _ => false,
        };
    }

    public PairRule Clone() => new()
    {
        RuleType = RuleType,
        DoctorA = DoctorA,
        TargetDoctors = new List<string>(TargetDoctors),
        DayScope = DayScope,
    };
}

/// <summary>
/// Požadavek na minimální počet lékařů s danou atestací na směně.
/// </summary>
public class QualificationRequirement
{
    [JsonPropertyName("qualification")]
    public string Qualification { get; set; } = string.Empty;

    [JsonPropertyName("min_count")]
    public int MinCount { get; set; } = 1;

    [JsonPropertyName("shift_scope")]
    public string ShiftScope { get; set; } = ConfigConstants.ShiftScopeAll;

    public QualificationRequirement() { }

    public QualificationRequirement(string qualification, int minCount = 1, string shiftScope = ConfigConstants.ShiftScopeAll)
    {
        Qualification = qualification;
        MinCount = minCount;
        ShiftScope = shiftScope;
        Normalize();
    }

    public void Normalize()
    {
        Qualification = (Qualification ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(Qualification))
        {
            throw new ArgumentException("Požadavek na atestaci musí obsahovat název atestace.");
        }
        if (MinCount < 0)
        {
            throw new ArgumentException("Minimální počet lékařů s atestací nesmí být záporný.");
        }
        ShiftScope = string.IsNullOrWhiteSpace(ShiftScope) ? ConfigConstants.ShiftScopeAll : ShiftScope.Trim().ToUpperInvariant();
        if (ShiftScope != ConfigConstants.ShiftScopeAll && ShiftScope != ShiftConstants.ShiftDay && ShiftScope != ShiftConstants.ShiftNight)
        {
            throw new ArgumentException($"Neplatný rozsah směn pro atestaci: {ShiftScope}");
        }
    }

    public bool AppliesToShift(string shiftType)
    {
        if (ShiftScope == ConfigConstants.ShiftScopeAll)
        {
            return true;
        }
        return ShiftScope == ShiftConstants.NormalizeShift(shiftType);
    }

    public QualificationRequirement Clone() => new()
    {
        Qualification = Qualification,
        MinCount = MinCount,
        ShiftScope = ShiftScope,
    };
}

/// <summary>
/// Výjimka počtu požadovaných lékařů pro konkrétní den.
/// </summary>
public class DailyDemandOverride
{
    [JsonPropertyName("DAY")]
    public int? Day { get; set; }

    [JsonPropertyName("NIGHT")]
    public int? Night { get; set; }

    public DailyDemandOverride Clone() => new() { Day = Day, Night = Night };
}

/// <summary>
/// Kompletní konfigurace oddělení, pravidel a parametrů paralelního řešiče.
/// </summary>
public class HospitalConfig
{
    [JsonPropertyName("hospital_name")]
    public string HospitalName { get; set; } = "Nemocniční oddělení";

    [JsonPropertyName("days_count")]
    public int DaysCount { get; set; } = 7;

    [JsonPropertyName("start_weekday")]
    public int StartWeekday { get; set; } = 0;

    [JsonPropertyName("weekday_day_doctors")]
    public int WeekdayDayDoctors { get; set; } = 1;

    [JsonPropertyName("weekend_day_doctors")]
    public int WeekendDayDoctors { get; set; } = 1;

    [JsonPropertyName("weekday_night_doctors")]
    public int WeekdayNightDoctors { get; set; } = 1;

    [JsonPropertyName("weekend_night_doctors")]
    public int WeekendNightDoctors { get; set; } = 1;

    [JsonPropertyName("daily_demand_overrides")]
    public Dictionary<string, DailyDemandOverride> DailyDemandOverrides { get; set; } = new();

    [JsonPropertyName("max_one_shift_per_day")]
    public bool MaxOneShiftPerDay { get; set; } = true;

    [JsonPropertyName("forbid_day_after_night")]
    public bool ForbidDayAfterNight { get; set; } = true;

    [JsonPropertyName("doctors")]
    public List<Doctor> Doctors { get; set; } = new();

    [JsonPropertyName("qualification_requirements")]
    public List<QualificationRequirement> QualificationRequirements { get; set; } = new();

    [JsonPropertyName("pair_rules")]
    public List<PairRule> PairRules { get; set; } = new();

    [JsonPropertyName("worker_count")]
    public int WorkerCount { get; set; } = 4;

    [JsonPropertyName("search_mode")]
    public string SearchMode { get; set; } = ConfigConstants.ModeLimit;

    [JsonPropertyName("solution_limit")]
    public int SolutionLimit { get; set; } = 10;

    [JsonPropertyName("timeout_seconds")]
    public double TimeoutSeconds { get; set; } = 10.0;

    public static int MachineMaxWorkers => Math.Max(1, Environment.ProcessorCount);

    public void Normalize()
    {
        HospitalName = string.IsNullOrWhiteSpace(HospitalName) ? "Nemocniční oddělení" : HospitalName.Trim();
        StartWeekday = ((StartWeekday % 7) + 7) % 7;
        if (WorkerCount < 1)
        {
            WorkerCount = 1;
        }
        else if (WorkerCount > MachineMaxWorkers)
        {
            WorkerCount = MachineMaxWorkers;
        }

        SearchMode = string.IsNullOrWhiteSpace(SearchMode) ? ConfigConstants.ModeLimit : SearchMode.Trim().ToUpperInvariant();
        if (SearchMode != ConfigConstants.ModeUnlimited && SearchMode != ConfigConstants.ModeLimit && SearchMode != ConfigConstants.ModeTimeout)
        {
            throw new ArgumentException($"Neplatný režim vyhledávání: {SearchMode}");
        }

        DailyDemandOverrides ??= new Dictionary<string, DailyDemandOverride>();
        Doctors ??= new List<Doctor>();
        QualificationRequirements ??= new List<QualificationRequirement>();
        PairRules ??= new List<PairRule>();

        foreach (var doctor in Doctors)
        {
            doctor.Normalize();
            if (DaysCount >= 0)
            {
                doctor.EnsureDays(DaysCount);
            }
        }

        foreach (var req in QualificationRequirements)
        {
            req.Normalize();
        }

        foreach (var rule in PairRules)
        {
            rule.Normalize();
        }
    }

    public int GetWeekday(int dayIndex) => ((StartWeekday + dayIndex) % 7 + 7) % 7;

    public bool IsWeekend(int dayIndex) => GetWeekday(dayIndex) >= 5;

    public int GetRequiredDoctors(int dayIndex, string shiftType)
    {
        var shiftKey = ShiftConstants.NormalizeShift(shiftType);
        string key = dayIndex.ToString();
        if (DailyDemandOverrides.TryGetValue(key, out var ov) && ov != null)
        {
            if (shiftKey == ShiftConstants.ShiftDay && ov.Day.HasValue)
            {
                return ov.Day.Value;
            }
            if (shiftKey == ShiftConstants.ShiftNight && ov.Night.HasValue)
            {
                return ov.Night.Value;
            }
        }

        if (IsWeekend(dayIndex))
        {
            return shiftKey == ShiftConstants.ShiftDay ? WeekendDayDoctors : WeekendNightDoctors;
        }

        return shiftKey == ShiftConstants.ShiftDay ? WeekdayDayDoctors : WeekdayNightDoctors;
    }

    public Doctor? GetDoctorByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        var trimmed = name.Trim();
        return Doctors.FirstOrDefault(d => d.Name == name)
            ?? Doctors.FirstOrDefault(d => string.Equals(d.Name.Trim(), trimmed, StringComparison.Ordinal));
    }

    public HospitalConfig Clone()
    {
        var copy = new HospitalConfig
        {
            HospitalName = HospitalName,
            DaysCount = DaysCount,
            StartWeekday = StartWeekday,
            WeekdayDayDoctors = WeekdayDayDoctors,
            WeekendDayDoctors = WeekendDayDoctors,
            WeekdayNightDoctors = WeekdayNightDoctors,
            WeekendNightDoctors = WeekendNightDoctors,
            DailyDemandOverrides = DailyDemandOverrides.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
            MaxOneShiftPerDay = MaxOneShiftPerDay,
            ForbidDayAfterNight = ForbidDayAfterNight,
            Doctors = Doctors.Select(d => d.Clone()).ToList(),
            QualificationRequirements = QualificationRequirements.Select(q => q.Clone()).ToList(),
            PairRules = PairRules.Select(r => r.Clone()).ToList(),
            WorkerCount = WorkerCount,
            SearchMode = SearchMode,
            SolutionLimit = SolutionLimit,
            TimeoutSeconds = TimeoutSeconds,
        };
        copy.Normalize();
        return copy;
    }

    public static int ParseStartWeekday(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int num))
        {
            return ((num % 7) + 7) % 7;
        }

        string text = (element.ToString() ?? "0").Trim().ToLowerInvariant();
        return text switch
        {
            "0" or "po" or "pondělí" or "pondeli" or "mon" or "monday" => 0,
            "1" or "út" or "ut" or "úterý" or "utery" or "tue" or "tuesday" => 1,
            "2" or "st" or "středa" or "streda" or "wed" or "wednesday" => 2,
            "3" or "čt" or "ct" or "čtvrtek" or "ctvrtek" or "thu" or "thursday" => 3,
            "4" or "pá" or "pa" or "pátek" or "patek" or "fri" or "friday" => 4,
            "5" or "so" or "sobota" or "sat" or "saturday" => 5,
            "6" or "ne" or "neděle" or "nedele" or "sun" or "sunday" => 6,
            _ => ((int.Parse(text) % 7) + 7) % 7,
        };
    }
}
