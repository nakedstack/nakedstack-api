using System.Text.RegularExpressions;
using NakedStack.Contracts.Rendering;

namespace NakedStack.Api.Rendering;

/// <summary>
/// Interpreta il markdown semplice prodotto dall'AI (paragrafi, liste, tabelle, blocchi di codice,
/// grassetto, codice inline, [[termini]]) e lo converte in nodi di rendering.
/// Il client non fa alcuna conversione: mappa solo i nodi su elementi HTML.
/// </summary>
public static class MarkdownRenderer
{
    private static readonly Regex FenceRegex = new(@"^```(\w*)\n([\s\S]*)\n```$", RegexOptions.Compiled);
    private static readonly Regex ListItemRegex = new(@"(?:^|\n)(?:[-*]|\d+\.)\s", RegexOptions.Compiled);
    private static readonly Regex TableSeparatorRegex = new(@"^\|[-|\s:]+\|$", RegexOptions.Compiled);
    private static readonly Regex UnorderedItemRegex = new(@"^[-*]\s", RegexOptions.Compiled);
    private static readonly Regex OrderedItemRegex = new(@"^\d+\.\s", RegexOptions.Compiled);

    /// <summary>Versione testuale semplice per il pannello chat: rimuove i marcatori markdown e i termini correlati.</summary>
    public static string ToPlainText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var display = text.Split("---RELATED---")[0];
        display = Regex.Replace(display, @"\[\[(.+?)\]\]", "$1");
        display = display.Replace("**", string.Empty);
        display = Regex.Replace(display, @"`([^`]+)`", "$1");
        return display.Trim();
    }

    /// <summary>Interpreta un testo completo (risposta AI) in una sequenza di blocchi di rendering.</summary>
    public static List<RenderNode> RenderDocument(string? text)
    {
        var result = new List<RenderNode>();
        if (string.IsNullOrWhiteSpace(text)) return result;

        // Tronca al marker ---RELATED--- e separa in blocchi, mantenendo interi i blocchi di codice.
        var display = text.Split("---RELATED---")[0].Trim();
        foreach (var block in SplitIntoBlocks(display))
        {
            result.Add(RenderBlock(block));
        }
        return result;
    }

    /// <summary>Interpreta un singolo blocco (paragrafo, codice, tabella, lista mista).</summary>
    public static RenderNode RenderBlock(string text)
    {
        var fence = FenceRegex.Match(text);
        if (fence.Success)
        {
            return new RenderNode { Type = "code", Language = fence.Groups[1].Value, Text = fence.Groups[2].Value };
        }

        var nonEmpty = text.Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (nonEmpty.Count >= 2 && nonEmpty.All(l => l.TrimStart().StartsWith('|')))
        {
            return RenderTable(text);
        }

        if (ListItemRegex.IsMatch(text))
        {
            return RenderMixedBlock(text);
        }

        return new RenderNode { Type = "paragraph", Children = Tokenize(text) };
    }

    /// <summary>Separa il testo in blocchi, mantenendo uniti i blocchi di codice con righe vuote interne.</summary>
    public static List<string> SplitIntoBlocks(string text)
    {
        var lines = text.Split('\n');
        var blocks = new List<string>();
        var current = new List<string>();
        var inCode = false;

        void Flush()
        {
            if (current.Count == 0) return;
            var joined = string.Join('\n', current).Trim();
            current.Clear();
            if (joined.Length == 0) return;
            foreach (var part in Regex.Split(joined, @"\n{2,}"))
            {
                var trimmed = part.Trim();
                if (trimmed.Length > 0) blocks.Add(trimmed);
            }
        }

        foreach (var line in lines)
        {
            if (line.StartsWith("```"))
            {
                if (!inCode)
                {
                    Flush();
                    inCode = true;
                    current.Add(line);
                }
                else
                {
                    current.Add(line);
                    blocks.Add(string.Join('\n', current));
                    current.Clear();
                    inCode = false;
                }
            }
            else
            {
                current.Add(line);
            }
        }

        Flush();
        return blocks;
    }

    private static RenderNode RenderTable(string text)
    {
        var lines = text.Split('\n').Where(l => l.TrimStart().StartsWith('|')).ToList();
        var dataLines = lines.Where(l => !TableSeparatorRegex.IsMatch(l.Trim())).ToList();
        var table = new RenderNode { Type = "table", Children = new List<RenderNode>() };
        if (dataLines.Count == 0) return table;

        var rows = dataLines.Select(ParseRow).ToList();
        var head = new RenderNode { Type = "table-head", Children = new List<RenderNode>() };
        head.Children!.Add(new RenderNode
        {
            Type = "table-row",
            Children = rows[0].Select(cell => new RenderNode { Type = "table-cell", Children = Tokenize(cell) }).ToList(),
        });
        table.Children!.Add(head);

        if (rows.Count > 1)
        {
            var body = new RenderNode { Type = "table-body", Children = new List<RenderNode>() };
            foreach (var row in rows.Skip(1))
            {
                body.Children!.Add(new RenderNode
                {
                    Type = "table-row",
                    Children = row.Select(cell => new RenderNode { Type = "table-cell", Children = Tokenize(cell) }).ToList(),
                });
            }
            table.Children.Add(body);
        }
        return table;
    }

    private static List<string> ParseRow(string line)
    {
        var parts = line.Split('|');
        return parts.Skip(1).Take(Math.Max(0, parts.Length - 2)).Select(c => c.Trim()).ToList();
    }

    private static RenderNode RenderMixedBlock(string text)
    {
        // Segmenti: testo, lista non ordinata, lista ordinata.
        var segments = new List<(string Kind, List<string> Lines)>();
        foreach (var line in text.Split('\n'))
        {
            if (UnorderedItemRegex.IsMatch(line))
            {
                var item = UnorderedItemRegex.Replace(line, string.Empty);
                if (segments.Count > 0 && segments[^1].Kind == "ul") segments[^1].Lines.Add(item);
                else segments.Add(("ul", new List<string> { item }));
            }
            else if (OrderedItemRegex.IsMatch(line))
            {
                var item = OrderedItemRegex.Replace(line, string.Empty);
                if (segments.Count > 0 && segments[^1].Kind == "ol") segments[^1].Lines.Add(item);
                else segments.Add(("ol", new List<string> { item }));
            }
            else if (line.Trim().Length > 0)
            {
                if (segments.Count > 0 && segments[^1].Kind == "text") segments[^1].Lines.Add(line);
                else segments.Add(("text", new List<string> { line }));
            }
        }

        if (segments.Count == 0) return new RenderNode { Type = "paragraph", Children = new List<RenderNode>() };
        if (segments.Count == 1 && segments[0].Kind == "text")
        {
            return new RenderNode { Type = "paragraph", Children = Tokenize(string.Join('\n', segments[0].Lines)) };
        }

        var container = new RenderNode { Type = "mixed", Children = new List<RenderNode>() };
        foreach (var (kind, lines) in segments)
        {
            if (kind == "text")
            {
                container.Children!.Add(new RenderNode { Type = "paragraph", Children = Tokenize(string.Join(' ', lines)) });
            }
            else
            {
                container.Children!.Add(new RenderNode
                {
                    Type = kind,
                    Children = lines.Select(item => new RenderNode { Type = "li", Children = Tokenize(item) }).ToList(),
                });
            }
        }
        return container;
    }

    /// <summary>Tokenizza il testo inline: codice, grassetto, [[termini]] e testo semplice.</summary>
    public static List<RenderNode> Tokenize(string text)
    {
        var tokens = new List<RenderNode>();
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end != -1)
                {
                    tokens.Add(new RenderNode { Type = "inline-code", Text = text[(i + 1)..end] });
                    i = end + 1;
                    continue;
                }
            }

            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end != -1)
                {
                    tokens.Add(new RenderNode { Type = "bold", Text = text[(i + 2)..end] });
                    i = end + 2;
                    continue;
                }
            }

            if (i + 1 < text.Length && text[i] == '[' && text[i + 1] == '[')
            {
                var end = text.IndexOf("]]", i + 2, StringComparison.Ordinal);
                if (end != -1)
                {
                    tokens.Add(new RenderNode { Type = "keyword", Text = text[(i + 2)..end] });
                    i = end + 2;
                    continue;
                }
            }

            // Nessun marcatore valido inizia esattamente a i: cerca il prossimo marcatore dopo i.
            var candidates = new List<int>();
            var nextTick = text.IndexOf('`', i + 1);
            if (nextTick != -1) candidates.Add(nextTick);
            var nextBold = text.IndexOf("**", i + 1, StringComparison.Ordinal);
            if (nextBold != -1) candidates.Add(nextBold);
            var nextKeyword = text.IndexOf("[[", i + 1, StringComparison.Ordinal);
            if (nextKeyword != -1) candidates.Add(nextKeyword);

            if (candidates.Count == 0)
            {
                tokens.Add(new RenderNode { Type = "text", Text = text[i..] });
                break;
            }

            var nextSpecial = candidates.Min();
            tokens.Add(new RenderNode { Type = "text", Text = text[i..nextSpecial] });
            i = nextSpecial;
        }
        return tokens;
    }
}
