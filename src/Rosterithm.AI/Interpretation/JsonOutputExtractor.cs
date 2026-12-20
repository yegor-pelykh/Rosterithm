namespace Rosterithm.AI.Interpretation;

internal static class JsonOutputExtractor
{
    public static string? ExtractObject(string? text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        while (trimmed.StartsWith("</think>", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["</think>".Length..].TrimStart();
        }

        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = trimmed.IndexOf('\n');
            if (firstNewLine >= 0)
            {
                trimmed = trimmed[(firstNewLine + 1)..];
            }

            var fenceIndex = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (fenceIndex >= 0)
            {
                trimmed = trimmed[..fenceIndex];
            }

            trimmed = trimmed.Trim();
        }

        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        return start >= 0 && end > start ? trimmed[start..(end + 1)] : null;
    }
}
