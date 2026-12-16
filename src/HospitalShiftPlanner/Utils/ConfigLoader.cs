using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HospitalShiftPlanner.Models;

namespace HospitalShiftPlanner.Utils;

/// <summary>
/// Načítání a ukládání konfigurací JSON a export výsledků do JSON nebo tisknutelného HTML.
/// </summary>
public static class ConfigLoader
{
    public static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    public static HospitalConfig LoadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException($"Konfigurační soubor nebyl nalezen: {filePath}");
        }

        string json;
        try
        {
            json = File.ReadAllText(filePath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Nepodařilo se načíst konfigurační soubor: {ex.Message}", ex);
        }

        return ParseFromJson(json);
    }

    public static HospitalConfig ParseFromJson(string json)
    {
        HospitalConfig? config;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("Konfigurace nemocnice musí být JSON objekt.");
            }

            config = JsonSerializer.Deserialize<HospitalConfig>(json, PrettyJsonOptions)
                ?? throw new ArgumentException("Nepodařilo se deserializovat konfiguraci nemocnice.");

            if (doc.RootElement.TryGetProperty("start_weekday", out var swEl))
            {
                config.StartWeekday = HospitalConfig.ParseStartWeekday(swEl);
            }
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"Neplatný formát JSON v konfiguračním souboru: {ex.Message}", ex);
        }

        config.Normalize();
        return config;
    }

    public static bool SaveToFile(HospitalConfig config, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Cesta k výstupnímu souboru nesmí být prázdná.");
        }

        string? parent = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        config.Normalize();
        string json = JsonSerializer.Serialize(config, PrettyJsonOptions) + "\n";
        File.WriteAllText(filePath, json, new UTF8Encoding(false));
        return true;
    }

    public static string BuildResultsJson(HospitalConfig config, IReadOnlyList<ScheduleResult> results)
    {
        var payload = new Dictionary<string, object?>
        {
            ["exported_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            ["hospital_name"] = config.HospitalName,
            ["days_count"] = config.DaysCount,
            ["start_weekday"] = config.StartWeekday,
            ["search_mode"] = config.SearchMode,
            ["results_count"] = results.Count,
            ["results"] = results,
        };
        return JsonSerializer.Serialize(payload, PrettyJsonOptions) + "\n";
    }

    public static bool ExportResultsToJson(HospitalConfig config, IReadOnlyList<ScheduleResult> results, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Cesta k exportnímu JSON souboru nesmí být prázdná.");
        }

        string? parent = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(outputPath, BuildResultsJson(config, results), new UTF8Encoding(false));
        return true;
    }

    public static string BuildResultsHtml(HospitalConfig config, IReadOnlyList<ScheduleResult> results)
    {
        string exportedAt = DateTime.Now.ToString("dd. MM. yyyy HH:mm:ss");
        string safeHospital = WebUtility.HtmlEncode(config.HospitalName);
        string startDayName = ShiftConstants.WeekdayNamesCs[((config.StartWeekday % 7) + 7) % 7];

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"cs\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\">");
        sb.AppendLine($"  <title>Rozpis směn – {safeHospital}</title>");
        sb.AppendLine("  <style>");
        sb.AppendLine("    body { font-family: 'Segoe UI', Arial, sans-serif; margin: 28px; color: #1f2937; background: #ffffff; }");
        sb.AppendLine("    h1 { color: #0f4c81; margin-bottom: 6px; }");
        sb.AppendLine("    h2 { color: #1e3a5f; margin-top: 28px; border-bottom: 2px solid #cbd5e1; padding-bottom: 4px; }");
        sb.AppendLine("    h3 { color: #334155; margin-top: 18px; margin-bottom: 8px; }");
        sb.AppendLine("    .meta { color: #475569; margin-bottom: 20px; font-size: 14px; }");
        sb.AppendLine("    table { width: 100%; border-collapse: collapse; margin-bottom: 18px; font-size: 14px; }");
        sb.AppendLine("    th, td { border: 1px solid #cbd5e1; padding: 8px 10px; text-align: left; }");
        sb.AppendLine("    th { background-color: #e2e8f0; font-weight: 600; }");
        sb.AppendLine("    tr.weekend td { background-color: #f1f5f9; }");
        sb.AppendLine("    .num { text-align: right; }");
        sb.AppendLine("    .empty { padding: 14px; background: #fef2f2; border: 1px solid #fecaca; color: #991b1b; }");
        sb.AppendLine("    .variant { page-break-inside: avoid; margin-bottom: 32px; }");
        sb.AppendLine("    @media print { body { margin: 12px; } }");
        sb.AppendLine("  </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine($"  <h1>Rozpis služeb – {safeHospital}</h1>");
        sb.AppendLine($"  <div class=\"meta\">Délka období: <strong>{config.DaysCount} dnů</strong> | Začátek: <strong>{WebUtility.HtmlEncode(startDayName)}</strong> | Nalezených variant: <strong>{results.Count}</strong> | Vytvořeno: {WebUtility.HtmlEncode(exportedAt)}</div>");

        if (results.Count == 0)
        {
            sb.AppendLine("  <div class=\"empty\">Nebyly nalezeny žádné platné rozpisy směn.</div>");
        }
        else
        {
            for (int i = 0; i < results.Count; i++)
            {
                AppendResultSection(sb, config, results[i], i + 1);
            }
        }

        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    public static bool ExportResultsToHtml(HospitalConfig config, IReadOnlyList<ScheduleResult> results, string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Cesta k exportnímu HTML souboru nesmí být prázdná.");
        }

        string? parent = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        File.WriteAllText(outputPath, BuildResultsHtml(config, results), new UTF8Encoding(false));
        return true;
    }

    private static void AppendResultSection(StringBuilder sb, HospitalConfig config, ScheduleResult result, int variantNumber)
    {
        sb.AppendLine("  <section class=\"variant\">");
        sb.AppendLine($"    <h2>Varianta rozpisu #{variantNumber} (Skóre preferencí: {result.PreferenceScore})</h2>");
        sb.AppendLine("    <h3>Kalendář směn</h3>");
        sb.AppendLine("    <table>");
        sb.AppendLine("      <thead><tr><th>Den</th><th>Den v týdnu</th><th>Denní směna (12h)</th><th>Noční směna (12h)</th></tr></thead>");
        sb.AppendLine("      <tbody>");

        for (int dayIndex = 0; dayIndex < result.Assignments.Count; dayIndex++)
        {
            int weekdayIndex = config.GetWeekday(dayIndex);
            string weekdayName = ShiftConstants.WeekdayNamesCs[weekdayIndex];
            string rowClass = weekdayIndex >= 5 ? " class=\"weekend\"" : "";
            var entry = result.Assignments[dayIndex];
            string dayText = entry.Day.Count > 0 ? string.Join(", ", entry.Day) : "–";
            string nightText = entry.Night.Count > 0 ? string.Join(", ", entry.Night) : "–";

            sb.AppendLine($"        <tr{rowClass}><td>Den {dayIndex + 1}</td><td>{WebUtility.HtmlEncode(weekdayName)}</td><td>{WebUtility.HtmlEncode(dayText)}</td><td>{WebUtility.HtmlEncode(nightText)}</td></tr>");
        }

        sb.AppendLine("      </tbody>");
        sb.AppendLine("    </table>");
        sb.AppendLine("    <h3>Souhrn směn podle lékařů</h3>");
        sb.AppendLine("    <table>");
        sb.AppendLine("      <thead><tr><th>Lékař</th><th>Atestace</th><th class=\"num\">Denní směny</th><th class=\"num\">Noční směny</th><th class=\"num\">Celkem směn</th></tr></thead>");
        sb.AppendLine("      <tbody>");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var doctor in config.Doctors)
        {
            seen.Add(doctor.Name);
            var counts = result.GetDoctorCounts(doctor.Name);
            string quals = doctor.Qualifications.Count > 0 ? string.Join(", ", doctor.Qualifications) : "–";
            sb.AppendLine($"        <tr><td>{WebUtility.HtmlEncode(doctor.Name)}</td><td>{WebUtility.HtmlEncode(quals)}</td><td class=\"num\">{counts.Day}</td><td class=\"num\">{counts.Night}</td><td class=\"num\"><strong>{counts.Total}</strong></td></tr>");
        }

        foreach (var extraName in result.DoctorCounts.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (seen.Contains(extraName)) continue;
            var counts = result.GetDoctorCounts(extraName);
            sb.AppendLine($"        <tr><td>{WebUtility.HtmlEncode(extraName)}</td><td>–</td><td class=\"num\">{counts.Day}</td><td class=\"num\">{counts.Night}</td><td class=\"num\"><strong>{counts.Total}</strong></td></tr>");
        }

        sb.AppendLine("      </tbody>");
        sb.AppendLine("    </table>");
        sb.AppendLine("  </section>");
    }
}
