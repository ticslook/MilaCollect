using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MilaCollect.Web.Publico;

/// <summary>
/// O mesmo "markdown simples" do termo no app (Views/MarkdownLite.cs), em HTML seguro:
/// # títulos, - listas, 1. listas numeradas, linha em branco = parágrafo, **negrito**, *itálico* ou _itálico_.
/// </summary>
public static partial class MarkdownHtml
{
    [GeneratedRegex(@"^(\d+)[.)]\s+(.*)$")]
    private static partial Regex NumberedRegex();

    [GeneratedRegex(@"(\*\*[^*]+\*\*|\*[^*\s][^*]*\*|_[^_\s][^_]*_)")]
    private static partial Regex InlineRegex();

    public static string Render(string? text)
    {
        var html = new StringBuilder();
        var paragraph = new StringBuilder();
        string? list = null;

        void FlushParagraph()
        {
            if (paragraph.Length == 0) return;
            html.Append("<p>").Append(Inline(paragraph.ToString())).Append("</p>");
            paragraph.Clear();
        }
        void CloseList()
        {
            if (list is null) return;
            html.Append(list == "ol" ? "</ol>" : "</ul>");
            list = null;
        }

        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) { FlushParagraph(); CloseList(); continue; }

            if (trimmed.StartsWith('#'))
            {
                FlushParagraph(); CloseList();
                int level = Math.Min(3, trimmed.TakeWhile(c => c == '#').Count());
                html.Append($"<h{level + 1}>").Append(Inline(trimmed.TrimStart('#').Trim())).Append($"</h{level + 1}>");
                continue;
            }

            string? kind = null, content = null;
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• ")) { kind = "ul"; content = trimmed[2..].Trim(); }
            else if (NumberedRegex().Match(trimmed) is { Success: true } m) { kind = "ol"; content = m.Groups[2].Value; }

            if (kind is not null)
            {
                FlushParagraph();
                if (list != kind) { CloseList(); html.Append(kind == "ol" ? "<ol>" : "<ul>"); list = kind; }
                html.Append("<li>").Append(Inline(content!)).Append("</li>");
                continue;
            }

            CloseList();
            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(trimmed);
        }
        FlushParagraph(); CloseList();
        return html.ToString();
    }

    private static string Inline(string text)
    {
        var sb = new StringBuilder();
        int pos = 0;
        foreach (Match m in InlineRegex().Matches(text))
        {
            sb.Append(WebUtility.HtmlEncode(text[pos..m.Index]));
            var token = m.Value;
            sb.Append(token.StartsWith("**")
                ? $"<strong>{WebUtility.HtmlEncode(token[2..^2])}</strong>"
                : $"<em>{WebUtility.HtmlEncode(token[1..^1])}</em>");
            pos = m.Index + m.Length;
        }
        sb.Append(WebUtility.HtmlEncode(text[pos..]));
        return sb.ToString();
    }

    /// <summary>Texto puro (para descrições curtas).</summary>
    public static string Plain(string? text) => WebUtility.HtmlEncode(text ?? "");
}
