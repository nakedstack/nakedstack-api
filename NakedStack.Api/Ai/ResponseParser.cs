using System.Text.RegularExpressions;
using NakedStack.Contracts.Legacy;

namespace NakedStack.Api.Ai;

/// <summary>Parser della risposta strutturata di ricerca (porting di src/lib/ai/parser.ts).</summary>
public static class ResponseParser
{
    private const string RelatedMarker = "---RELATED---";
    private static readonly Regex KeywordRegex = new(@"\[\[(.+?)\]\]", RegexOptions.Compiled);
    private static readonly Regex ListPrefixRegex = new(@"^[-*\d.]\s*", RegexOptions.Compiled);

    public static ParsedResponse Parse(string raw)
    {
        var parts = raw.Split(RelatedMarker);
        var mainText = parts.Length > 0 ? parts[0] : string.Empty;
        var relatedRaw = parts.Length > 1 ? parts[1] : string.Empty;

        var keywords = new List<string>();
        var cleanedText = KeywordRegex.Replace(mainText, match =>
        {
            var term = match.Groups[1].Value.Trim();
            if (term.Length > 0) keywords.Add(term);
            return match.Groups[1].Value;
        });

        var relatedTopics = relatedRaw
            .Split('\n')
            .Select(line => ListPrefixRegex.Replace(line, string.Empty).Trim())
            .Where(line => line.Length > 0)
            .ToList();

        return new ParsedResponse
        {
            Text = cleanedText.Trim(),
            Keywords = keywords.Distinct().ToList(),
            RelatedTopics = relatedTopics,
        };
    }
}
