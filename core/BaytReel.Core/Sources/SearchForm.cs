using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace BaytReel.Core.Sources;

/// <summary>
/// The search filters a website's list page offers visitors ("Floor", "Furnished", "Number of Bedrooms"), as text.
/// They tell which details the agency's site really has: a listing without one of them drops out of a visitor's
/// filtered search. Used when working out a reader map; nothing here is site-specific.
/// </summary>
public static partial class SearchForm
{
    private const int MinControls = 3;
    private const int MaxChars = 4000;
    private static readonly HtmlParser Parser = new();

    private const string Controls =
        "input:not([type=hidden]):not([aria-hidden=true]):not([type=submit]):not([type=button]):not([type=image]):not([type=reset]), select, textarea, "
        + "[role=combobox], [role=checkbox], [role=radio], [role=slider], [role=listbox]";

    /// <summary>
    /// The text of the part of the page that holds most of its form controls (the filter panel), with control names and
    /// placeholders; null when the page has no such part. Contact details are masked.
    /// </summary>
    public static string? Text(string html)
    {
        using var document = Parser.ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script, style, noscript, svg, template").ToList())
        {
            element.Remove();
        }

        // A custom select is often a [role=combobox] wrapped around an input: one control, not two.
        var all = document.QuerySelectorAll(Controls).ToHashSet();
        var controls = all.Where(c => !c.Ancestors<IElement>().Any(all.Contains)).ToList();
        if (controls.Count < MinControls)
        {
            return null;
        }

        // Each ancestor with the number of controls inside it; the panel is the one with the most whose text stays short
        // (the whole page holds every control too, but also every listing card).
        var counts = new Dictionary<IElement, int>();
        foreach (var control in controls)
        {
            for (var parent = control.ParentElement; parent is not null; parent = parent.ParentElement)
            {
                counts[parent] = counts.GetValueOrDefault(parent) + 1;
            }
        }

        var candidates = counts
            .Where(c => c.Value >= MinControls)
            .Select(c => (Element: c.Key, Count: c.Value, Text: Describe(c.Key)))
            .Where(c => c.Text.Length <= MaxChars)
            .ToList();
        if (candidates.Count == 0)
        {
            return null;
        }

        // A part holding nearly all of them is the panel; a bigger one adds a stray control (a sort box) and the cards.
        var most = candidates.Max(c => c.Count);
        var panel = candidates.Where(c => c.Count * 4 >= most * 3).MinBy(c => c.Text.Length);
        return ReaderMapDetector.MaskContacts(panel.Text);
    }

    /// <summary>The element's words, one piece per line, with each control's name, placeholder or label.</summary>
    private static string Describe(IElement root)
    {
        var lines = new List<string>();
        foreach (var node in root.Descendants())
        {
            switch (node)
            {
                case IText piece when Clean(piece.Data) is { Length: > 0 } words && piece.ParentElement?.LocalName != "option":
                    lines.Add(words);
                    break;
                case IElement { LocalName: "option" } option when Clean(option.TextContent) is { Length: > 0 } words:
                    lines.Add("  option: " + words);
                    break;
                case IElement element when element.Matches(Controls):
                    var hint = new[] { "aria-label", "placeholder", "name", "type" }
                        .Select(a => element.GetAttribute(a) is { Length: > 0 } v ? $"{a}={Clean(v)}" : null)
                        .OfType<string>();
                    lines.Add($"[{element.LocalName} {string.Join(' ', hint)}]");
                    break;
            }
        }

        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.Append(line).Append('\n');
            if (text.Length > MaxChars + 1)
            {
                break;
            }
        }

        return text.ToString().TrimEnd();
    }

    private static string Clean(string text) => Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
