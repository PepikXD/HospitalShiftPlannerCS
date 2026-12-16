using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using HospitalShiftPlanner.Models;

namespace HospitalShiftPlanner.Utils;

internal class StoredDoctorProfile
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

    [JsonPropertyName("weekly_pattern")]
    public List<DayScheduleSlot> WeeklyPattern { get; set; } = new();

    [JsonPropertyName("last_submitted_grid")]
    public List<DayScheduleSlot> LastSubmittedGrid { get; set; } = new();

    [JsonPropertyName("last_start_weekday")]
    public int? LastStartWeekday { get; set; }

    [JsonPropertyName("updated_at")]
    public string UpdatedAt { get; set; } = string.Empty;
}

internal class ProfileStoreFile
{
    [JsonPropertyName("profiles")]
    public Dictionary<string, StoredDoctorProfile> Profiles { get; set; } = new();
}

/// <summary>
/// Dlouhodobá paměť profilů lékařů a jejich týdenních vzorů dostupnosti.
/// </summary>
public class DoctorProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    public string FilePath { get; }

    public DoctorProfileStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(ProjectPaths.FindProjectRoot(), "data", "doctor_profiles.json")
            : Path.GetFullPath(filePath);
    }

    private ProfileStoreFile ReadStore()
    {
        if (!File.Exists(FilePath))
        {
            return new ProfileStoreFile();
        }

        string content = File.ReadAllText(FilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(content))
        {
            return new ProfileStoreFile();
        }

        var data = JsonSerializer.Deserialize<ProfileStoreFile>(content, JsonOptions);
        if (data == null || data.Profiles == null)
        {
            return new ProfileStoreFile();
        }
        return data;
    }

    private void WriteStore(ProfileStoreFile data)
    {
        string? parent = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        string tempPath = FilePath + ".tmp";
        string json = JsonSerializer.Serialize(data, JsonOptions) + "\n";
        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, FilePath, overwrite: true);
    }

    private static List<DayScheduleSlot> BuildWeeklyPattern(List<DayScheduleSlot> scheduleGrid, int startWeekday)
    {
        var pattern = Enumerable.Range(0, 7).Select(_ => new DayScheduleSlot()).ToList();
        int start = ((startWeekday % 7) + 7) % 7;
        for (int i = 0; i < scheduleGrid.Count; i++)
        {
            int weekday = (start + i) % 7;
            pattern[weekday] = scheduleGrid[i].Clone();
        }
        return pattern;
    }

    private static StoredDoctorProfile BuildProfileEntry(Doctor doctor, int startWeekday)
    {
        var copy = doctor.Clone();
        return new StoredDoctorProfile
        {
            Name = copy.Name,
            Qualifications = copy.Qualifications,
            MinShiftsTotal = copy.MinShiftsTotal,
            MaxShiftsTotal = copy.MaxShiftsTotal,
            MinShiftsPerWeek = copy.MinShiftsPerWeek,
            MaxShiftsPerWeek = copy.MaxShiftsPerWeek,
            MinDayShiftsPerWeek = copy.MinDayShiftsPerWeek,
            MinNightShiftsPerWeek = copy.MinNightShiftsPerWeek,
            MaxConsecutiveDays = copy.MaxConsecutiveDays,
            MaxConsecutiveNights = copy.MaxConsecutiveNights,
            WeeklyPattern = BuildWeeklyPattern(copy.ScheduleGrid, startWeekday),
            LastSubmittedGrid = copy.ScheduleGrid,
            LastStartWeekday = ((startWeekday % 7) + 7) % 7,
            UpdatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
        };
    }

    public void SaveDoctorProfile(Doctor doctor, int startWeekday = 0)
    {
        if (string.IsNullOrWhiteSpace(doctor.Name))
        {
            throw new ArgumentException("Nelze uložit profil lékaře bez jména.");
        }

        var data = ReadStore();
        data.Profiles[doctor.Name] = BuildProfileEntry(doctor, startWeekday);
        WriteStore(data);
    }

    public int SaveAllProfilesFromConfig(HospitalConfig config)
    {
        var data = ReadStore();
        int count = 0;
        foreach (var doctor in config.Doctors)
        {
            if (!string.IsNullOrWhiteSpace(doctor.Name))
            {
                data.Profiles[doctor.Name] = BuildProfileEntry(doctor, config.StartWeekday);
                count++;
            }
        }
        WriteStore(data);
        return count;
    }

    private static StoredDoctorProfile? FindProfile(Dictionary<string, StoredDoctorProfile> profiles, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        if (profiles.TryGetValue(name, out var exact))
        {
            return exact;
        }
        string trimmed = name.Trim();
        if (profiles.TryGetValue(trimmed, out var trimmedMatch))
        {
            return trimmedMatch;
        }
        foreach (var kv in profiles)
        {
            if (string.Equals(kv.Key.Trim(), trimmed, StringComparison.Ordinal))
            {
                return kv.Value;
            }
        }
        return null;
    }

    private static List<DayScheduleSlot> BuildGridForPeriod(StoredDoctorProfile profile, int daysCount, int startWeekday)
    {
        int start = ((startWeekday % 7) + 7) % 7;
        if (profile.LastSubmittedGrid != null
            && profile.LastSubmittedGrid.Count == daysCount
            && profile.LastStartWeekday.HasValue
            && ((profile.LastStartWeekday.Value % 7) + 7) % 7 == start)
        {
            return profile.LastSubmittedGrid.Select(s => s.Clone()).ToList();
        }

        var pattern = Enumerable.Range(0, 7)
            .Select(i => i < profile.WeeklyPattern.Count ? profile.WeeklyPattern[i].Clone() : new DayScheduleSlot())
            .ToList();

        var rebuilt = new List<DayScheduleSlot>(daysCount);
        for (int dayIndex = 0; dayIndex < daysCount; dayIndex++)
        {
            int weekday = (start + dayIndex) % 7;
            rebuilt.Add(pattern[weekday].Clone());
        }
        return rebuilt;
    }

    public Doctor? LoadDoctorForPeriod(string name, int daysCount, int startWeekday = 0)
    {
        var data = ReadStore();
        var profile = FindProfile(data.Profiles, name);
        if (profile == null)
        {
            return null;
        }

        var doc = new Doctor
        {
            Name = string.IsNullOrWhiteSpace(profile.Name) ? name : profile.Name,
            Qualifications = new List<string>(profile.Qualifications),
            MinShiftsTotal = profile.MinShiftsTotal,
            MaxShiftsTotal = profile.MaxShiftsTotal,
            MinShiftsPerWeek = profile.MinShiftsPerWeek,
            MaxShiftsPerWeek = profile.MaxShiftsPerWeek,
            MinDayShiftsPerWeek = profile.MinDayShiftsPerWeek,
            MinNightShiftsPerWeek = profile.MinNightShiftsPerWeek,
            MaxConsecutiveDays = profile.MaxConsecutiveDays,
            MaxConsecutiveNights = profile.MaxConsecutiveNights,
            ScheduleGrid = BuildGridForPeriod(profile, daysCount, startWeekday),
        };
        doc.EnsureDays(daysCount);
        return doc;
    }

    public List<string> ListSavedDoctorNames()
    {
        var data = ReadStore();
        return data.Profiles.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    public bool DeleteDoctorProfile(string name)
    {
        var data = ReadStore();
        if (data.Profiles.Remove(name))
        {
            WriteStore(data);
            return true;
        }
        return false;
    }

    public int ApplyRememberedProfiles(HospitalConfig config)
    {
        var data = ReadStore();
        int applied = 0;
        foreach (var doctor in config.Doctors)
        {
            var profile = FindProfile(data.Profiles, doctor.Name);
            if (profile == null) continue;

            doctor.Qualifications = new List<string>(profile.Qualifications);
            doctor.MinShiftsTotal = profile.MinShiftsTotal;
            doctor.MaxShiftsTotal = profile.MaxShiftsTotal;
            doctor.MinShiftsPerWeek = profile.MinShiftsPerWeek;
            doctor.MaxShiftsPerWeek = profile.MaxShiftsPerWeek;
            doctor.MinDayShiftsPerWeek = profile.MinDayShiftsPerWeek;
            doctor.MinNightShiftsPerWeek = profile.MinNightShiftsPerWeek;
            doctor.MaxConsecutiveDays = profile.MaxConsecutiveDays;
            doctor.MaxConsecutiveNights = profile.MaxConsecutiveNights;
            doctor.ScheduleGrid = BuildGridForPeriod(profile, config.DaysCount, config.StartWeekday);
            doctor.EnsureDays(config.DaysCount);
            applied++;
        }
        return applied;
    }
}
