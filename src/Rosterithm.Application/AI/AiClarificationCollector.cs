namespace Rosterithm.Application.AI;

internal sealed class AiClarificationCollector
{
    public List<AiClarification> Items { get; } = [];

    public void Add(string code, string detail = "", IReadOnlyList<string>? options = null)
    {
        var item = new AiClarification(code, detail ?? string.Empty, options);
        if (
            !Items.Any(existing =>
                existing.Code == item.Code
                && string.Equals(existing.Detail, item.Detail, StringComparison.Ordinal)
                && existing.ChoiceOptions.SequenceEqual(item.ChoiceOptions)
            )
        )
        {
            Items.Add(item);
        }
    }
}

internal static class AiUnsupportedCollector
{
    public static List<string> AddUnique(List<string>? unsupported, string? instruction)
    {
        unsupported ??= [];
        var text = (instruction ?? string.Empty).Trim();
        if (!unsupported.Any(item => string.Equals(item?.Trim(), text, StringComparison.Ordinal)))
        {
            unsupported.Add(text);
        }

        return unsupported;
    }
}
