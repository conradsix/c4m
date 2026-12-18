namespace ConradSix.C4M.Services;

using System.Net;
using System.Text.RegularExpressions;

// A block's label as one line of plain text. Markdown's syntax goes and its text stays, so a label keeps its own
// punctuation, such as parentheses, a C# or a snake_case name.
internal static partial class LabelText
{
    // A summary shows a label's first 80 characters, so the start of a long body is enough. It also bounds the
    // patterns' backtracking.
    private const int MaximumSourceLength = 1000;

    public static string FromMarkdown(string value)
    {
        var text = (value.Length > MaximumSourceLength ? value[..MaximumSourceLength] : value).ReplaceLineEndings("\n");
        text = ThematicBreakRegex().Replace(text, string.Empty);
        text = ContainerMarkerRegex().Replace(text, string.Empty);
        text = HeadingRegex().Replace(text, "$1");
        text = AutolinkRegex().Replace(text, "$1");
        text = InlineTagRegex().Replace(text, string.Empty);
        text = TagRegex().Replace(text, " ");
        text = CodeSpanRegex().Replace(text, "$2");

        // Each pass takes one level of nesting apart, such as an image inside a link or emphasis inside strong text.
        for (var pass = 0; pass < 3; pass++)
        {
            var next = LinkRegex().Replace(text, "$1");
            next = StarEmphasisRegex().Replace(next, "$2");
            next = UnderscoreEmphasisRegex().Replace(next, "$2");
            next = StrikethroughRegex().Replace(next, "$1");
            if (next == text)
            {
                break;
            }

            text = next;
        }

        text = WebUtility.HtmlDecode(EscapeRegex().Replace(text, "$1"));
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    // A line of three or more -, * or _, or a setext heading's line of =.
    [GeneratedRegex(
        @"^[ \t]*(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,}|=+[ \t]*)$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ThematicBreakRegex();

    // Quote and bullet markers at the start of a line.
    [GeneratedRegex(@"^[ \t]*(?:(?:>|[-*+](?=[ \t]))[ \t]*)+", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ContainerMarkerRegex();

    // A heading's opening #s, and any closing ones.
    [GeneratedRegex(
        @"^[ \t]*#{1,6}(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();

    // <https://example.com> or <name@example.com>.
    [GeneratedRegex(
        @"(?<!\\)<([A-Za-z][A-Za-z0-9+.-]{1,31}:[^<>\s]*|[^<>\s@]+@[^<>\s@]+)>",
        RegexOptions.CultureInvariant)]
    private static partial Regex AutolinkRegex();

    // HTML tags that sit inside a line of text.
    [GeneratedRegex(
        @"(?<!\\)</?(?:a|abbr|b|cite|code|del|dfn|em|i|ins|kbd|mark|q|s|samp|small|span|strong|sub|sup|u|var)\b[^<>]*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineTagRegex();

    // Any other HTML tag, such as <br> or <p>, which separates words.
    [GeneratedRegex(@"(?<!\\)</?[A-Za-z][A-Za-z0-9-]*\b[^<>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"(?<![\\`])(`+)(?!`)(.+?)(?<!`)\1(?!`)", RegexOptions.CultureInvariant)]
    private static partial Regex CodeSpanRegex();

    // [text](url) and ![alt](src), whose url can hold one level of parentheses.
    [GeneratedRegex(@"(?<!\\)!?\[([^\[\]]*)\]\((?:[^()\n]|\([^()\n]*\))*\)", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"(?<![\\*])(\*{1,3})(?=\S)(.+?)(?<![\s\\*])\1(?!\*)", RegexOptions.CultureInvariant)]
    private static partial Regex StarEmphasisRegex();

    // Underscores inside a word, as in snake_case, aren't emphasis.
    [GeneratedRegex(
        @"(?<![\\\p{L}\p{N}_])(_{1,3})(?=\S)(.+?)(?<![\s\\_])\1(?![\p{L}\p{N}_])",
        RegexOptions.CultureInvariant)]
    private static partial Regex UnderscoreEmphasisRegex();

    [GeneratedRegex(@"(?<![\\~])~~(?=\S)(.+?)(?<![\s\\~])~~(?!~)", RegexOptions.CultureInvariant)]
    private static partial Regex StrikethroughRegex();

    // A backslash before ASCII punctuation, as in \* or \(.
    [GeneratedRegex(@"\\([!-/:-@\[-`{-~])", RegexOptions.CultureInvariant)]
    private static partial Regex EscapeRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
