using System.Text.RegularExpressions;
using NakedStack.Contracts.Ai;
using NakedStack.Contracts.Pages;

namespace NakedStack.Api.Rendering;

/// <summary>Converte il markdown prodotto dall'AI in blocchi dell'editor di pagina.</summary>
public static class MarkdownBlocks
{
    private static readonly Regex FenceRegex = new(@"^```(\w*)\n([\s\S]*)\n```$", RegexOptions.Compiled);
    private static readonly Regex HeadingRegex = new(@"^(#{1,3})\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex ListItemRegex = new(@"^([-*]|\d+\.)\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex TableSeparatorRegex = new(@"^\|[-|\s:]+\|$", RegexOptions.Compiled);

    public static List<BlockDraft> ToBlocks(string? markdown)
    {
        var blocks = new List<BlockDraft>();
        if (string.IsNullOrWhiteSpace(markdown)) return blocks;

        var display = markdown.Split("---RELATED---")[0].Trim();
        foreach (var raw in MarkdownRenderer.SplitIntoBlocks(display))
        {
            var text = raw.Trim();
            if (text.Length == 0) continue;

            var fence = FenceRegex.Match(text);
            if (fence.Success)
            {
                blocks.Add(new BlockDraft
                {
                    Type = BlockTypes.Code,
                    Text = fence.Groups[2].Value,
                    Content = new BlockContent { Language = fence.Groups[1].Value },
                });
                continue;
            }

            var lines = text.Split('\n');

            var heading = lines.Length == 1 ? HeadingRegex.Match(lines[0].Trim()) : Match.Empty;
            if (heading.Success)
            {
                var level = heading.Groups[1].Value.Length;
                blocks.Add(new BlockDraft
                {
                    Type = level == 1 ? BlockTypes.Heading1 : level == 2 ? BlockTypes.Heading2 : BlockTypes.Heading3,
                    Text = MarkdownRenderer.ToPlainText(heading.Groups[2].Value),
                });
                continue;
            }

            if (lines.Length >= 2 && lines.All(line => line.TrimStart().StartsWith('|')))
            {
                var rows = new List<List<string>>();
                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (TableSeparatorRegex.IsMatch(trimmed)) continue;
                    var parts = trimmed.Split('|');
                    var cells = parts.Skip(1).Take(Math.Max(0, parts.Length - 2)).Select(c => c.Trim()).ToList();
                    if (cells.Count > 0) rows.Add(cells);
                }
                if (rows.Count > 0)
                {
                    blocks.Add(new BlockDraft
                    {
                        Type = BlockTypes.Table,
                        Content = new BlockContent { Table = rows },
                        Text = string.Join(" ", rows.SelectMany(row => row)),
                    });
                    continue;
                }
            }

            if (lines.All(line => ListItemRegex.IsMatch(line.Trim())))
            {
                foreach (var line in lines)
                {
                    var match = ListItemRegex.Match(line.Trim());
                    var isBullet = match.Groups[1].Value is "-" or "*";
                    blocks.Add(new BlockDraft
                    {
                        Type = isBullet ? BlockTypes.BulletedListItem : BlockTypes.NumberedListItem,
                        Text = MarkdownRenderer.ToPlainText(match.Groups[2].Value),
                    });
                }
                continue;
            }

            var paragraph = string.Join(" ", lines.Select(line => line.Trim()));
            blocks.Add(new BlockDraft
            {
                Type = BlockTypes.Paragraph,
                Text = MarkdownRenderer.ToPlainText(paragraph),
            });
        }

        return blocks;
    }
}
