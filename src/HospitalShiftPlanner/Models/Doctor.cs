using System.Text.Json;
using System.Text.Json.Serialization;

namespace HospitalShiftPlanner.Models;

/// <summary>
/// Konstanty typů směn a stavů dostupnosti lékařů.
/// </summary>
public static class ShiftConstants
{
    public const string ShiftDay = "DAY";
    public const string ShiftNight = "NIGHT";

    public const string StateAvailable = "AVAILABLE";
    public const string StateUnavailable = "UNAVAILABLE";
    public const string StatePreferred = "PREFERRED";

    public static readonly string[] ValidShifts = { ShiftDay, ShiftNight };
    public static readonly string[] ValidStates = { StateAvailable, StateUnavailable, StatePreferred };

    public static readonly string[] WeekdayNamesCs =
    {
        "Pondělí", "Úterý", "Středa", "Čtvrtek", "Pátek", "Sobota", "Neděle"
    };

    public static string NormalizeShift(string? shiftType)
    {
        var key = (shiftType ?? string.Empty).Trim().ToUpperInvariant();
        if (key != ShiftDay && key != ShiftNight)
        {
            throw new ArgumentException($"Neplatný typ směny: {shiftType}");
        }
        return key;
    }

    public static string NormalizeState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return StateAvailable;
        }
        var normalized = state.Trim().ToUpperInvariant();
        if (normalized != StateAvailable && normalized != StateUnavailable && normalized != StatePreferred)
        {
            throw new ArgumentException($"Neplatný stav dostupnosti směny: {state}");
        }
        return normalized;
    }
}

/// <summary>
/// Stav dostupnosti jednoho dne (denní a noční směna).
/// </summary>
public class DayScheduleSlot
{
    [JsonPropertyName("DAY")]
    public string Day { get; set; } = ShiftConstants.StateAvailable;

    [JsonPropertyName("NIGHT")]
    public string Night { get; set; } = ShiftConstants.StateAvailable;

    public DayScheduleSlot() { }

    public DayScheduleSlot(string day, string night)
    {
        Day = ShiftConstants.NormalizeState(day);
        Night = ShiftConstants.NormalizeState(night);
    }

    public DayScheduleSlot Clone() => new(Day, Night);
}

/// <summary>
/// Reprezentuje jednoho lékaře, jeho atestace, limity směn a mřížku dostupnosti.
/// </summary>
public class Doctor
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("qualifications")]
    public List<string> Qualifications { get; set; } = new();

    [JsonPropertyName("min_shifts_total")]
    public int MinShiftsTotal { get; set; }

    [JsonPropertyName("max_shifts_total")]
    public int? MaxShiftsTotal { get; set; }

    [JsonPropertyName("min_shifts_per_week")]
    public int MinShiftsPerWeek { get; set; }

    [JsonPropertyName("max_shifts_per_week")]
    public int? MaxShiftsPerWeek { get; set; }

    [JsonPropertyName("min_day_shifts_per_week")]
    public int MinDayShiftsPerWeek { get; set; }

    [JsonPropertyName("min_night_shifts_per_week")]
    public int MinNightShiftsPerWeek { get; set; }

    [JsonPropertyName("max_consecutive_days")]
    public int? MaxConsecutiveDays { get; set; }

    [JsonPropertyName("max_consecutive_nights")]
    public int? MaxConsecutiveNights { get; set; }

    [JsonPropertyName("schedule_grid")]
    public List<DayScheduleSlot> ScheduleGrid { get; set; } = new();

    public Doctor() { }

    public Doctor(string name)
    {
        Name = (name ?? string.Empty).Trim();
    }

    /// <summary>
    /// Normalizuje pole lékaře a ověří platnost jména a stavů dostupnosti.
    /// </summary>
    public void Normalize()
    {
        Name = (Name ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(Name))
        {
            throw new ArgumentException("Lékař musí mít vyplněné jméno.");
        }

        Qualifications = (Qualifications ?? new List<string>())
            .Select(q => (q ?? string.Empty).Trim())
            .Where(q => !string.IsNullOrEmpty(q))
            .ToList();

        ScheduleGrid ??= new List<DayScheduleSlot>();
        for (int i = 0; i < ScheduleGrid.Count; i++)
        {
            ScheduleGrid[i] ??= new DayScheduleSlot();
            ScheduleGrid[i].Day = ShiftConstants.NormalizeState(ScheduleGrid[i].Day);
            ScheduleGrid[i].Night = ShiftConstants.NormalizeState(ScheduleGrid[i].Night);
        }
    }

    /// <summary>
    /// Doplní nebo zkrátí schedule_grid přesně na délku daysCount.
    /// </summary>
    public void EnsureDays(int daysCount)
    {
        if (daysCount < 0)
        {
            throw new ArgumentException("Počet dnů nesmí být záporný.");
        }

        ScheduleGrid ??= new List<DayScheduleSlot>();
        while (ScheduleGrid.Count < daysCount)
        {
            ScheduleGrid.Add(new DayScheduleSlot());
        }

        if (ScheduleGrid.Count > daysCount)
        {
            ScheduleGrid.RemoveRange(daysCount, ScheduleGrid.Count - daysCount);
        }
    }

    public string GetSlotState(int dayIndex, string shiftType)
    {
        var shiftKey = ShiftConstants.NormalizeShift(shiftType);
        if (dayIndex < 0 || dayIndex >= ScheduleGrid.Count)
        {
            return ShiftConstants.StateAvailable;
        }
        var slot = ScheduleGrid[dayIndex];
        return shiftKey == ShiftConstants.ShiftDay
            ? ShiftConstants.NormalizeState(slot.Day)
            : ShiftConstants.NormalizeState(slot.Night);
    }

    public void SetSlotState(int dayIndex, string shiftType, string state)
    {
        if (dayIndex < 0)
        {
            throw new ArgumentException("Index dne nesmí být záporný.");
        }
        var shiftKey = ShiftConstants.NormalizeShift(shiftType);
        var stateKey = ShiftConstants.NormalizeState(state);

        if (dayIndex >= ScheduleGrid.Count)
        {
            EnsureDays(dayIndex + 1);
        }

        if (shiftKey == ShiftConstants.ShiftDay)
        {
            ScheduleGrid[dayIndex].Day = stateKey;
        }
        else
        {
            ScheduleGrid[dayIndex].Night = stateKey;
        }
    }

    public bool HasQualification(string? qualificationName)
    {
        if (string.IsNullOrWhiteSpace(qualificationName))
        {
            return false;
        }
        var target = qualificationName.Trim();
        return Qualifications.Any(q => string.Equals(q.Trim(), target, StringComparison.OrdinalIgnoreCase));
    }

    public Doctor Clone()
    {
        return new Doctor
        {
            Name = Name,
            Qualifications = new List<string>(Qualifications),
            MinShiftsTotal = MinShiftsTotal,
            MaxShiftsTotal = MaxShiftsTotal,
            MinShiftsPerWeek = MinShiftsPerWeek,
            MaxShiftsPerWeek = MaxShiftsPerWeek,
            MinDayShiftsPerWeek = MinDayShiftsPerWeek,
            MinNightShiftsPerWeek = MinNightShiftsPerWeek,
            MaxConsecutiveDays = MaxConsecutiveDays,
            MaxConsecutiveNights = MaxConsecutiveNights,
            ScheduleGrid = ScheduleGrid.Select(s => s.Clone()).ToList(),
        };
    }
}
