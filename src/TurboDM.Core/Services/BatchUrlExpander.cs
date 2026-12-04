using System.Text.RegularExpressions;

namespace TurboDM.Core.Services;

public static partial class BatchUrlExpander
{
    private const int MaxExpandedUrls = 5000;

    /// <summary>
    /// Expands IDM-style wildcard patterns such as:
    /// https://example.com/file_[01-25].jpg
    /// https://example.com/part_[1-10:2].rar
    /// https://example.com/vol_[a-f].zip
    /// </summary>
    public static List<string> ExpandPattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return [];

        pattern = pattern.Trim();
        var results = new List<string> { pattern };

        foreach (Match match in WildcardTokenRegex().Matches(pattern))
        {
            var token = match.Value;
            var values = ExpandSingleToken(match);
            if (values.Count == 0)
                continue;

            var next = new List<string>(Math.Min(MaxExpandedUrls, results.Count * values.Count));
            foreach (var current in results)
            {
                int idx = current.IndexOf(token, StringComparison.Ordinal);
                if (idx < 0)
                {
                    next.Add(current);
                    continue;
                }

                foreach (var val in values)
                {
                    next.Add(string.Concat(current.AsSpan(0, idx), val, current.AsSpan(idx + token.Length)));
                    if (next.Count >= MaxExpandedUrls)
                        return next;
                }
            }
            results = next;
        }

        return results.Distinct(StringComparer.Ordinal).ToList();
    }

    public static List<string> ParseUrlList(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return [];

        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawLine in rawText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawLine.StartsWith('#'))
                continue;

            if (WildcardTokenRegex().IsMatch(rawLine))
            {
                foreach (var expanded in ExpandPattern(rawLine))
                {
                    if (Uri.TryCreate(expanded, UriKind.Absolute, out var u) &&
                        (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) &&
                        seen.Add(expanded))
                    {
                        results.Add(expanded);
                    }
                }
            }
            else if (Uri.TryCreate(rawLine, UriKind.Absolute, out var u) &&
                     (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) &&
                     seen.Add(rawLine))
            {
                results.Add(rawLine);
            }
        }

        return results;
    }

    private static List<string> ExpandSingleToken(Match match)
    {
        var numGroup = match.Groups["numStart"];
        if (numGroup.Success)
        {
            string startStr = match.Groups["numStart"].Value;
            string endStr = match.Groups["numEnd"].Value;
            string stepStr = match.Groups["step"].Value;

            if (!int.TryParse(startStr, out int start) || !int.TryParse(endStr, out int end))
                return [];

            int step = 1;
            if (!string.IsNullOrEmpty(stepStr) && int.TryParse(stepStr, out int parsedStep) && parsedStep > 0)
                step = parsedStep;

            int padWidth = (startStr.Length > 1 && startStr.StartsWith('0')) ||
                           (endStr.Length > 1 && endStr.StartsWith('0'))
                ? Math.Max(startStr.Length, endStr.Length)
                : 0;

            var list = new List<string>();
            if (start <= end)
            {
                for (int i = start; i <= end && list.Count < MaxExpandedUrls; i += step)
                    list.Add(padWidth > 0 ? i.ToString().PadLeft(padWidth, '0') : i.ToString());
            }
            else
            {
                for (int i = start; i >= end && list.Count < MaxExpandedUrls; i -= step)
                    list.Add(padWidth > 0 ? i.ToString().PadLeft(padWidth, '0') : i.ToString());
            }
            return list;
        }

        var charStartGroup = match.Groups["charStart"];
        if (charStartGroup.Success)
        {
            char cStart = charStartGroup.Value[0];
            char cEnd = match.Groups["charEnd"].Value[0];
            if (char.IsUpper(cStart) != char.IsUpper(cEnd))
                return [];

            var list = new List<string>();
            if (cStart <= cEnd)
            {
                for (char c = cStart; c <= cEnd; c++)
                    list.Add(c.ToString());
            }
            else
            {
                for (char c = cStart; c >= cEnd; c--)
                    list.Add(c.ToString());
            }
            return list;
        }

        return [];
    }

    [GeneratedRegex(@"\[(?:(?<numStart>\d+)-(?<numEnd>\d+)(?::(?<step>\d+))?|(?<charStart>[a-zA-Z])-(?<charEnd>[a-zA-Z]))\]")]
    private static partial Regex WildcardTokenRegex();
}
