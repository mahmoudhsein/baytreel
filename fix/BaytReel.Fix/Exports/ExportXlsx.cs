using System.Globalization;
using System.IO.Compression;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Fix.Duplicates;
using BaytReel.Fix.Proposals;

namespace BaytReel.Fix.Exports;

/// <summary>
/// The export as XLSX (architecture §5, step 5): a sheet of changes, one row per change, and a sheet of listings to
/// take down (duplicates) with the listing to keep instead. Headings and decision words in the export's language;
/// Arabic sheets read right to left.
/// </summary>
public static class ExportXlsx
{
    private static readonly Dictionary<string, (string Changes, string TakeDown, string[] TakeDownHeadings)> Words = new()
    {
        [Languages.English] = ("Changes", "Take down", ["REF", "Link", "Keep instead", "Decided by", "Decided on"]),
        [Languages.Arabic] = ("التعديلات", "للحذف", ["المرجع", "الرابط", "الإعلان الذي يبقى", "قرّره", "التاريخ"]),
    };

    public static byte[] Write(IReadOnlyList<ExportRow> rows, string language)
    {
        language = Languages.OrDefault(language);
        var words = Words[language];
        var removals = rows.Where(IsRemoval).ToList();
        var changes = rows.Where(r => !IsRemoval(r)).Select(r => ExportCsv.Cells(r, language)).ToList();
        var sheets = new List<XlsxSheet> { new(words.Changes, ExportCsv.HeadingsFor(language), changes) };
        if (removals.Count > 0)
        {
            sheets.Add(new XlsxSheet(words.TakeDown, words.TakeDownHeadings, removals
                .Select(r => (IReadOnlyList<string?>)[r.Ref, r.Link, r.Reason, r.DecidedBy, r.DecidedAt.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)])
                .ToList()));
        }

        return Xlsx.Write(sheets, rightToLeft: language == Languages.Arabic);
    }

    private static bool IsRemoval(ExportRow row) =>
        row.Field == DuplicateEndpoints.StatusField && row.NewValue == DuplicateEndpoints.Removed && row.CheckCode == NearDuplicateRule.RuleCode;
}

/// <summary>Writes an export's file in its format, or a zip of one file per agent.</summary>
public static class ExportFile
{
    public static (byte[] Bytes, string ContentType) Write(IReadOnlyList<ExportRow> rows, string language, string format, bool byAgent, AgentRefs agents)
    {
        if (!byAgent)
        {
            return format == ExportFormats.Xlsx
                ? (ExportXlsx.Write(rows, language), Xlsx.ContentType)
                : (ExportCsv.Write(rows, language), "text/csv; charset=utf-8");
        }

        var other = Languages.OrDefault(language) == Languages.Arabic ? "بدون-وكيل" : "no-agent";
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var group in rows.GroupBy(r => agents.AgentOf(r.Ref)).OrderBy(g => g.Key is null).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                var file = Write(group.ToList(), language, format, false, agents).Bytes;
                var entry = zip.CreateEntry($"baytreel-fix-{group.Key ?? other}.{format}", CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var stream = entry.Open();
                stream.Write(file);
            }
        }

        return (buffer.ToArray(), "application/zip");
    }
}
