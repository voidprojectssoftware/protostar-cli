using System.Text;

namespace Protostar.Cli;

/// <summary>Spectre markup, as <see cref="Mark.Draw"/> and <see cref="Theme"/> write it, as HTML: each style a <c>span</c> with classes.</summary>
/// <remarks>
/// Only the styles the CLI uses have a class: <c>bold</c>, and <see cref="Theme"/>'s colours as <c>accent</c>, <c>ok</c>,
/// <c>warn</c>, <c>fail</c> and <c>muted</c>. Any other style still opens a span, with no class, so the spans stay balanced.
/// Text is HTML-encoded, so markup carrying a <c>&lt;</c> or a quote cannot open a tag or an attribute.
/// </remarks>
internal static class MarkupHtml
{
    public static string ToHtml(string markup)
    {
        var html = new StringBuilder();
        var open = 0;
        for (var i = 0; i < markup.Length; i++)
        {
            var c = markup[i];
            if (c == '[' && i + 1 < markup.Length && markup[i + 1] == '[' || c == ']' && i + 1 < markup.Length && markup[i + 1] == ']')
            {
                Encode(html, c);
                i++;
                continue;
            }

            var end = c == '[' ? markup.IndexOf(']', i + 1) : -1;
            if (end < 0)
            {
                Encode(html, c);
                continue;
            }

            var style = markup[(i + 1)..end];
            i = end;
            if (style == "/")
            {
                if (open > 0)
                {
                    html.Append("</span>");
                    open--;
                }
                continue;
            }

            var classes = string.Join(' ', style.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Class).OfType<string>().Distinct());
            html.Append(classes.Length == 0 ? "<span>" : $"<span class=\"{classes}\">");
            open++;
        }

        for (; open > 0; open--)
            html.Append("</span>");
        return html.ToString();
    }

    private static string? Class(string style) => style.ToLowerInvariant() switch
    {
        "bold" => "bold",
        "#875fd7" or "purple" => "accent",
        Theme.Ok => "ok",
        "#af5f00" or "yellow" => "warn",
        Theme.Fail => "fail",
        Theme.Muted => "muted",
        _ => null,
    };

    private static void Encode(StringBuilder html, char c) => html.Append(c switch
    {
        '&' => "&amp;",
        '<' => "&lt;",
        '>' => "&gt;",
        '"' => "&quot;",
        '\'' => "&#39;",
        _ => c.ToString(),
    });
}
