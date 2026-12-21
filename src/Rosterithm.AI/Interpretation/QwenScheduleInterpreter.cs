using System.Text.Json;
using Rosterithm.Application.AI;

namespace Rosterithm.AI.Interpretation;

public sealed class QwenScheduleInterpreter : IScheduleDescriptionInterpreter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
    };

    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(4);

    private readonly IInferenceEngine _engine;

    public QwenScheduleInterpreter(IInferenceEngine engine)
    {
        _engine = engine;
    }

    public async Task<AiInterpretationResult> InterpretAsync(
        AiInterpretationContext context,
        string userText,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!AiTextPolicy.TryNormalize(userText, out var normalizedText))
        {
            var code = (userText ?? string.Empty).Trim().Length == 0 ? "empty_text" : "text_too_long";
            return new AiInterpretationResult(null, [new AiClarification(code)], [], string.Empty);
        }

        if (context.Employees.All(employee => employee.IsArchived))
        {
            return new AiInterpretationResult(null, [new AiClarification("no_employees")], [], string.Empty);
        }

        var request = AiPromptBuilder.Build(context, normalizedText);
        InferenceResponse response;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(GenerationTimeout);
        try
        {
            response = await _engine.GenerateAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AiInterpretationResult(null, [new AiClarification("model_timeout")], [], string.Empty);
        }

        var rawText = response.Text ?? string.Empty;
        var json = JsonOutputExtractor.ExtractObject(rawText);
        if (json is null)
        {
            return new AiInterpretationResult(
                null,
                [new AiClarification("invalid_model_output", "empty_or_no_json")],
                [],
                rawText,
                "empty_or_no_json"
            );
        }

        AiRawProposal? raw;
        try
        {
            raw = JsonSerializer.Deserialize<AiRawProposal>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return new AiInterpretationResult(
                null,
                [new AiClarification("invalid_model_output", "invalid_json")],
                [],
                rawText,
                ex.Message
            );
        }

        if (raw is null)
        {
            return new AiInterpretationResult(
                null,
                [new AiClarification("invalid_model_output", "invalid_json")],
                [],
                rawText,
                "null"
            );
        }

        try
        {
            return AiInterpretationParser.Parse(context, raw, rawText, normalizedText);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new AiInterpretationResult(
                null,
                [new AiClarification("invalid_model_output", "semantic_parse_error")],
                [],
                rawText,
                ex.Message
            );
        }
    }
}
