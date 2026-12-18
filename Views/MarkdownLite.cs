using System.Text;
using System.Text.RegularExpressions;

namespace MilaCollect.Views;

/// <summary>
/// Formatação simples para textos longos (termo de consentimento):
/// "# " / "## " / "### " títulos, "- " ou "* " listas, "1. " listas numeradas, linha em branco = parágrafo,
/// **negrito** e *itálico* (ou _itálico_).
/// </summary>
public static partial class MarkdownLite
{
    private static Color R(string key) => (Color)Application.Current!.Resources[key];

    [GeneratedRegex(@"^(\d+)[.)]\s+(.*)$")]
    private static partial Regex NumberedRegex();

    [GeneratedRegex(@"(\*\*[^*]+\*\*|\*[^*\s][^*]*\*|_[^_\s][^_]*_)")]
    private static partial Regex InlineRegex();

    public static View Render(string? text, double fontSize = 16)
    {
        var stack = new VerticalStackLayout { Spacing = 10 };
        var paragraph = new StringBuilder();

        void FlushParagraph()
        {
            if (paragraph.Length == 0) return;
            stack.Children.Add(Inline(paragraph.ToString(), fontSize, R("TextDark")));
            paragraph.Clear();
        }

        foreach (var raw in (text ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0) { FlushParagraph(); continue; }

            if (trimmed.StartsWith('#'))
            {
                FlushParagraph();
                int level = trimmed.TakeWhile(c => c == '#').Count();
                var title = trimmed[level..].Trim();
                var label = Inline(title, level == 1 ? fontSize + 6 : level == 2 ? fontSize + 3 : fontSize + 1, R("Green800"));
                label.FontFamily = "OpenSansSemibold";
                label.Margin = new Thickness(0, 6, 0, 0);
                stack.Children.Add(label);
                continue;
            }

            string? bullet = null, content = null;
            if (trimmed.StartsWith("- ") || trimmed.StartsWith("* ") || trimmed.StartsWith("• "))
            {
                bullet = "•";
                content = trimmed[2..].Trim();
            }
            else if (NumberedRegex().Match(trimmed) is { Success: true } m)
            {
                bullet = m.Groups[1].Value + ".";
                content = m.Groups[2].Value;
            }

            if (bullet != null)
            {
                FlushParagraph();
                var grid = new Grid { ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) }, ColumnSpacing = 8, Margin = new Thickness(6, 0, 0, 0) };
                grid.Add(new Label { Text = bullet, FontSize = fontSize, TextColor = R("Green700"), FontFamily = "OpenSansSemibold" }, 0, 0);
                grid.Add(Inline(content!, fontSize, R("TextDark")), 1, 0);
                stack.Children.Add(grid);
                continue;
            }

            if (paragraph.Length > 0) paragraph.Append(' ');
            paragraph.Append(trimmed);
        }
        FlushParagraph();
        return stack;
    }

    /// <summary>Label com negrito/itálico em trechos.</summary>
    private static Label Inline(string text, double fontSize, Color color)
    {
        var label = new Label { FontSize = fontSize, TextColor = color, LineHeight = 1.25 };
        if (!InlineRegex().IsMatch(text))
        {
            label.Text = text;
            return label;
        }
        var fs = new FormattedString();
        int pos = 0;
        foreach (Match m in InlineRegex().Matches(text))
        {
            if (m.Index > pos) fs.Spans.Add(new Span { Text = text[pos..m.Index] });
            var token = m.Value;
            if (token.StartsWith("**"))
                fs.Spans.Add(new Span { Text = token[2..^2], FontAttributes = FontAttributes.Bold });
            else
                fs.Spans.Add(new Span { Text = token[1..^1], FontAttributes = FontAttributes.Italic });
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) fs.Spans.Add(new Span { Text = text[pos..] });
        label.FormattedText = fs;
        return label;
    }
}
