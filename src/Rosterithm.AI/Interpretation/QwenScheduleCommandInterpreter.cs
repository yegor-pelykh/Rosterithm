using System.Text.Json;
using Rosterithm.Application.AI;

namespace Rosterithm.AI.Interpretation;

public sealed class QwenScheduleCommandInterpreter : IScheduleCommandInterpreter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
    };

    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(4);

    private readonly IInferenceEngine _engine;

    public QwenScheduleCommandInterpreter(IInferenceEngine engine)
    {
        _engine = engine;
    }

    public async Task<AiCommandResult> InterpretAsync(
        AiCommandContext context,
        string userText,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!AiTextPolicy.TryNormalize(userText, out var normalizedText))
        {
            var code = (userText ?? string.Empty).Trim().Length == 0 ? "empty_text" : "text_too_long";
            return new AiCommandResult(null, [new AiClarification(code)], [], string.Empty);
        }

        if (context.Employees.All(employee => employee.IsArchived))
        {
            return new AiCommandResult(null, [new AiClarification("no_employees")], [], string.Empty);
        }

        var request = AiCommandPromptBuilder.Build(context, normalizedText);
        InferenceResponse response;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(GenerationTimeout);
        try
        {
            response = await _engine.GenerateAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AiCommandResult(null, [new AiClarification("model_timeout")], [], string.Empty);
        }

        var rawText = response.Text ?? string.Empty;
        var json = ExtractJsonObject(rawText);
        if (json is null)
        {
            return new AiCommandResult(
                null,
                [new AiClarification("invalid_model_output", "empty_or_no_json")],
                [],
                rawText
            );
        }

        AiRawCommand? raw;
        try
        {
            raw = JsonSerializer.Deserialize<AiRawCommand>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return new AiCommandResult(
                null,
                [new AiClarification("invalid_model_output", "invalid_json")],
                [],
                rawText
            );
        }

        if (raw is null)
        {
            return new AiCommandResult(
                null,
                [new AiClarification("invalid_model_output", "invalid_json")],
                [],
                rawText
            );
        }

        try
        {
            return AiCommandParser.Parse(context, context.Version, raw, rawText);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AiCommandResult(
                null,
                [new AiClarification("invalid_model_output", "semantic_parse_error")],
                [],
                rawText
            );
        }
    }

    private static string? ExtractJsonObject(string text)
    {
        var trimmed = text.Trim();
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
