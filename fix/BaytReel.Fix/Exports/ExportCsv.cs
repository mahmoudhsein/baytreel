using System.Text;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Fix.Proposals;

namespace BaytReel.Fix.Exports;

/// <summary>
/// One approved fix as the agency will apply it. <c>Part</c>: the old and new values are a piece of the field (a word,
/// some lines), to replace inside it; an empty new value removes that piece.
/// </summary>
public sealed record ExportRow(
    string? Ref,
    string? Link,
    string? Field,
    string? OldValue,
    string? NewValue,
    string CheckCode,
    ProposalStatus Status,
    string? Reason,
    string? DecidedBy,
    DateTimeOffset DecidedAt,
    bool Part = false);

/// <summary>
/// Writes the export as CSV (UTF-8 with a byte order mark, so Excel shows Arabic correctly). Listing
/// text is untrusted: a cell that a spreadsheet would read as a formula gets a leading apostrophe.
/// </summary>
public static class ExportCsv
{
    private static readonly Dictionary<string, string[]> Headings = new()
    {
        [Languages.English] = ["REF", "Link", "Field", "Current value", "New value", "Check", "Decision", "Note", "Decided by", "Decided on"],
        [Languages.Arabic] = ["المرجع", "الرابط", "الحقل", "القيمة الحالية", "القيمة الجديدة", "الفحص", "القرار", "ملاحظة", "قرّره", "التاريخ"],
    };

    private static readonly Dictionary<string, (string Approved, string Edited, string FollowUp, string DuplicateOf, string ReplacePart, string RemovePart)> Decisions = new()
    {
        [Languages.English] = ("Approved", "Edited", "Check and follow up", "Duplicate of {0}; take this one down",
            "Approved: replace this text in the field", "Approved: remove this text from the field"),
        [Languages.Arabic] = ("موافَق عليه", "معدَّل", "للتحقّق والمتابعة", "مكرَّر للإعلان {0}؛ يُرجى حذف هذا الإعلان",
            "موافَق عليه: استبدل هذا النص في الحقل", "موافَق عليه: احذف هذا النص من الحقل"),
    };

    public static IReadOnlyList<string> HeadingsFor(string language) => Headings[Languages.OrDefault(language)];

    /// <summary>One row's cells as the agency reads them, before any CSV quoting.</summary>
    public static IReadOnlyList<string?> Cells(ExportRow row, string language)
    {
        var words = Decisions[Languages.OrDefault(language)];
        var decision = row.Status == ProposalStatus.Edited ? words.Edited
            : row.Field is null && row.NewValue is null ? words.FollowUp
            : row.Part && row.NewValue == "" ? words.RemovePart
            : row.Part ? words.ReplacePart
            : words.Approved;
        // A near-duplicate removal keeps the REF of the listing kept instead in its reason.
        var note = row.CheckCode == NearDuplicateRule.RuleCode && row.Status != ProposalStatus.Rejected
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, words.DuplicateOf, row.Reason ?? "")
            : row.Reason;
        return [
            row.Ref, row.Link, row.Field, row.OldValue, row.NewValue, row.CheckCode.Replace('_', ' '), decision, note, row.DecidedBy,
            row.DecidedAt.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        ];
    }

    public static byte[] Write(IEnumerable<ExportRow> rows, string language)
    {
        language = Languages.OrDefault(language);
        var text = new StringBuilder();
        Line(text, Headings[language]);
        foreach (var row in rows)
        {
            Line(text, Cells(row, language));
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    private static void Line(StringBuilder text, IReadOnlyList<string?> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                text.Append(',');
            }

            text.Append(Cell(cells[i]));
        }

        text.Append("\r\n");
    }

    public static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            value = "'" + value;
        }

        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
