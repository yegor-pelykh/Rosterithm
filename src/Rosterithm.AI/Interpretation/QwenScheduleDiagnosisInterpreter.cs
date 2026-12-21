using System.Text.Json;
using System.Text.Json.Serialization;
using Rosterithm.Application.AI;

namespace Rosterithm.AI.Interpretation;

public sealed class QwenScheduleDiagnosisInterpreter : IScheduleDiagnosisInterpreter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(3);

    private readonly IInferenceEngine _engine;

    public QwenScheduleDiagnosisInterpreter(IInferenceEngine engine)
    {
        _engine = engine;
    }

    public async Task<ScheduleDiagnosisCandidate?> DiagnoseAsync(
        ScheduleDiagnosisContext context,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = AiDiagnosisPromptBuilder.Build(context, context.Language);
        InferenceResponse response;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(GenerationTimeout);
        try
        {
            response = await _engine.GenerateAsync(request, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiInferenceException(AiInferenceErrorCode.GenerationFailed, "timeout");
        }

        var json = JsonOutputExtractor.ExtractObject(response.Text);
        if (json is null)
        {
            return null;
        }

        AiDiagnosisDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<AiDiagnosisDto>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (dto?.Causes is null || dto.Suggestions is null)
        {
            return null;
        }

        var causes = new List<ScheduleDiagnosisCause>();
        foreach (var item in dto.Causes)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Title))
            {
                continue;
            }

            causes.Add(new ScheduleDiagnosisCause(item.Title.Trim(), (item.Explanation ?? string.Empty).Trim()));
        }

        var suggestions = new List<ScheduleDiagnosisSuggestionDraft>();
        foreach (var item in dto.Suggestions)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrWhiteSpace(item.Description))
            {
                continue;
            }

            if (!Enum.TryParse<ScheduleDiagnosisSuggestionType>(item.ChangeType, ignoreCase: true, out var type))
            {
                return null;
            }

            suggestions.Add(
                new ScheduleDiagnosisSuggestionDraft(
                    item.Title.Trim(),
                    item.Description.Trim(),
                    type,
                    item.Target,
                    item.Employee,
                    item.SecondEmployee,
                    item.Date,
                    item.DateTo,
                    item.Number
                )
            );
        }

        return new ScheduleDiagnosisCandidate(causes, suggestions);
    }

    private sealed class AiDiagnosisDto
    {
        public List<AiDiagnosisCauseDto?>? Causes { get; set; }
        public List<AiDiagnosisSuggestionDto?>? Suggestions { get; set; }
    }

    private sealed class AiDiagnosisCauseDto
    {
        public string? Title { get; set; }
        public string? Explanation { get; set; }
    }

    private sealed class AiDiagnosisSuggestionDto
    {
        public string? Title { get; set; }
        public string? Description { get; set; }
        public string? ChangeType { get; set; }
        public string? Target { get; set; }
        public string? Employee { get; set; }
        public string? SecondEmployee { get; set; }
        public string? Date { get; set; }
        public string? DateTo { get; set; }
        public double? Number { get; set; }
    }
}
