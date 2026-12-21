using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rosterithm.Application.AI;
using Rosterithm.Application.Scheduling;

namespace Rosterithm.AI.Interpretation;

public static class AiCommandHelpGrammar
{
    public const string CommandHelp = """
        root ::= "{" "\"causes\":" causes "," "\"suggestions\":" suggestions "}"
        causes ::= "[" (cause ("," cause)*)? "]"
        cause ::= "{" "\"title\":" string "," "\"explanation\":" string "}"
        suggestions ::= "[" (suggestion ("," suggestion)*)? "]"
        suggestion ::= "{" "\"title\":" string "," "\"description\":" string "}"
        string ::= "\"" ([^"\\\x7F\x00-\x1F] | "\\" (["\\/bfnrt] | "u" [0-9a-fA-F]{4}))* "\""
        """;
}

public static class AiCommandHelpPromptBuilder
{
    public const int MaxOutputTokens = 1600;

    private const string SystemPrompt = """
        You help a user fix an instruction in a schedule creation or editing dialog that produced blocking clarifications or unsupported requirements.
        You receive the user's instruction, the clarifications and unsupported requirements shown in the UI, the parsed plan summary, and a complete snapshot of the current schedule settings and data (or defaults for a new month).
        Your task: explain the actual mistake clearly and propose concrete ways to fix the instruction or settings.

        OUTPUT CONTRACT
        - Output only compact JSON matching the grammar: {"causes":[...],"suggestions":[...]}.
        - Write all text in the user's application language given below.
        - "causes": short, specific explanations. Each cause has "title" and "explanation".
          Explain arithmetic contradictions and conflicting values explicitly with numbers.
          If part of the instruction was accepted, say which part is valid according to the plan summary.
          Reuse the clarifications shown in the UI as confirmed facts and explain their practical meaning.
        - "suggestions": concrete fixes. Each suggestion has "title" and "description".
          Prefer exact corrected fragments or example wordings for the instruction in the user's language, in quotes, and/or exact setting changes with values.
          Use only employees, positions, dates, rules and values present in the instruction or data snapshot; never invent them.
          Do not claim you changed settings or ran the solver: suggestions are recommendations only.
        - Be concise and specific. Return at most 5 causes and at most 5 suggestions.
        - If the clarification is clear enough, still add useful example corrected wording or concrete alternatives.
        - Never mention hidden internal implementation codes or JSON keys in the user-facing text.
        - Important: the data snapshot, result facts and JSON contract use internal identifiers such as minHours, maxDailyHours, maxStaff, minStaff, setRule or removeRule, as well as any other key shown there.
          These internal identifiers are ONLY for your understanding and for structured fields.
          NEVER write such identifiers or key=value expressions in "title", "explanation" or "description"; do not quote keys from the snapshot or result facts.
          Always use natural human wording in the user's language, for example "monthly minimum hours", "maximum hours per day", "minimum headcount" or "minimum rest between shifts".
        """;

    public static InferenceRequest Build(CommandHelpContext context)
    {
        var sb = new StringBuilder();
        var languageName = ScheduleDescriptionService.NormalizeLanguage(context.Language) switch
        {
            "uk" => "Ukrainian (uk)",
            "en" => "English (en)",
            _ => "Russian (ru)",
        };
        sb.Append("Application language: ").Append(languageName).Append("\n\n");
        sb.Append("USER INSTRUCTION (verbatim):\n<<<\n").Append(context.SourceText.Trim()).Append("\n>>>\n\n");
        sb.Append("UI CLARIFICATIONS SHOWN TO THE USER:\n");
        if (context.Clarifications.Count == 0)
        {
            sb.Append("- none\n");
        }
        else
        {
            foreach (var clarification in context.Clarifications)
            {
                sb.Append("- ").Append(clarification).Append('\n');
            }
        }

        sb.Append("\nUI UNSUPPORTED REQUIREMENTS:\n");
        if (context.Unsupported.Count == 0)
        {
            sb.Append("- none\n");
        }
        else
        {
            foreach (var item in context.Unsupported)
            {
                sb.Append("- ").Append(item).Append('\n');
            }
        }

        sb.Append("\nPARSED PLAN SUMMARY SHOWN TO THE USER:\n");
        sb.Append(string.IsNullOrWhiteSpace(context.Summary) ? "(none)" : context.Summary.Trim()).Append("\n\n");
        sb.Append("CURRENT DATA SNAPSHOT:\n");
        if (context.SnapshotRequest is null)
        {
            sb.Append("(snapshot unavailable)\n");
        }
        else
        {
            AiDiagnosisPromptBuilder.AppendSolverSnapshot(sb, context.SnapshotRequest);
        }

        return new InferenceRequest(SystemPrompt, sb.ToString(), AiCommandHelpGrammar.CommandHelp, MaxOutputTokens);
    }
}

public sealed class QwenScheduleCommandHelpInterpreter : IScheduleCommandHelpInterpreter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
    };

    private static readonly TimeSpan GenerationTimeout = TimeSpan.FromMinutes(3);

    private readonly IInferenceEngine _engine;

    public QwenScheduleCommandHelpInterpreter(IInferenceEngine engine)
    {
        _engine = engine;
    }

    public async Task<ScheduleDiagnosisCandidate?> ExplainAsync(
        CommandHelpContext context,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = AiCommandHelpPromptBuilder.Build(context);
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

        CommandHelpDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<CommandHelpDto>(json, JsonOptions);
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

            suggestions.Add(
                new ScheduleDiagnosisSuggestionDraft(
                    item.Title.Trim(),
                    item.Description.Trim(),
                    ScheduleDiagnosisSuggestionType.Other
                )
            );
        }

        return new ScheduleDiagnosisCandidate(causes, suggestions);
    }

    private sealed class CommandHelpDto
    {
        public List<CommandHelpCauseDto?>? Causes { get; set; }
        public List<CommandHelpSuggestionDto?>? Suggestions { get; set; }
    }

    private sealed class CommandHelpCauseDto
    {
        public string? Title { get; set; }
        public string? Explanation { get; set; }
    }

    private sealed class CommandHelpSuggestionDto
    {
        public string? Title { get; set; }
        public string? Description { get; set; }
    }
}
