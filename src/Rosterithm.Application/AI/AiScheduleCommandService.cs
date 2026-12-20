using System.Text.Json;
using System.Text.Json.Serialization;
using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public sealed class AiScheduleCommandService
{
    private readonly DocumentWorkspace _workspace;
    private readonly IScheduleCommandInterpreter _interpreter;
    private readonly ScheduleCalculationService _calculationService;

    public AiScheduleCommandService(
        DocumentWorkspace workspace,
        IScheduleCommandInterpreter interpreter,
        ScheduleCalculationService calculationService
    )
    {
        _workspace = workspace;
        _interpreter = interpreter;
        _calculationService = calculationService;
    }

    public async Task<AiCommandResult> InterpretAsync(
        Guid periodId,
        Guid versionId,
        string text,
        CancellationToken cancellationToken = default
    )
    {
        if (!AiTextPolicy.TryNormalize(text, out var normalizedText))
        {
            var code = (text ?? string.Empty).Trim().Length == 0 ? "empty_text" : "text_too_long";
            return new AiCommandResult(null, [new AiClarification(code)], [], string.Empty);
        }

        var view = await _workspace.GetScheduleAsync(periodId, versionId, cancellationToken).ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, versionId.ToString("D"));
        if (view.IsArchived)
        {
            throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, versionId.ToString("D"));
        }

        var employees = view
            .Roster.OrderBy(employee => employee.SortOrder)
            .ThenBy(employee => employee.EmployeeId)
            .Select(employee => new Employee(
                employee.EmployeeId,
                employee.LastName,
                employee.FirstName,
                employee.Position,
                view.CreatedAtUtc,
                view.CreatedAtUtc,
                null
            ))
            .ToArray();
        var context = new AiCommandContext
        {
            PeriodId = periodId,
            VersionId = versionId,
            Year = view.Year,
            Month = view.Month,
            CollectiveName = _workspace.Current?.Collective.Name ?? string.Empty,
            Employees = employees,
            CurrentConfig = view.Config,
            Today = DateOnly.FromDateTime(DateTime.Today),
            Version = view,
        };
        return await _interpreter.InterpretAsync(context, normalizedText, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiCommandApplyOutcome> ApplyAssignmentsAsync(
        AiCommandResult result,
        string sourceText,
        CancellationToken cancellationToken = default
    )
    {
        var plan = RequireApplicable(result);
        var normalizedText = RequireSourceText(sourceText);
        if (plan.AssignmentEdits.Count == 0)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "no_assignment_edits");
        }

        var original = await _workspace
            .GetScheduleAsync(plan.PeriodId, plan.VersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, plan.VersionId.ToString("D"));
        EnsureSourceUnchanged(plan, original);
        var updated = await ApplyAssignmentEditsAsync(original, plan, cancellationToken).ConfigureAwait(false);
        var applied = plan.AssignmentEdits.Count;
        var currentVersionId = updated.VersionId;

        await _workspace
            .SaveAiRequestAsync(
                currentVersionId,
                normalizedText,
                SerializePlan(plan, result.RawJson),
                "command",
                CancellationToken.None
            )
            .ConfigureAwait(false);
        return new AiCommandApplyOutcome(
            plan.PeriodId,
            currentVersionId,
            false,
            null,
            null,
            [],
            applied,
            AssignmentsChanged: !SameAssignments(original.Assignments, updated.Assignments)
        );
    }

    public async Task<AiCommandApplyOutcome> ApplyRulesAndRegenerateAsync(
        AiCommandResult result,
        string sourceText,
        RegenerationArea? areaOverride = null,
        CancellationToken cancellationToken = default
    )
    {
        var plan = RequireApplicable(result);
        var normalizedText = RequireSourceText(sourceText);
        if (!plan.RulesChanged)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, "no_config_changes");
        }

        var original = await _workspace
            .GetScheduleAsync(plan.PeriodId, plan.VersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, plan.VersionId.ToString("D"));
        EnsureSourceUnchanged(plan, original);
        var originalAssignments = original.Assignments;
        var source = await ApplyAssignmentEditsAsync(original, plan, cancellationToken).ConfigureAwait(false);
        var configured = await _workspace
            .SavePlanningConfigAsync(
                source.VersionId,
                plan.ProposedConfig,
                CancellationToken.None,
                ScheduleFingerprint.Compute(source)
            )
            .ConfigureAwait(false);
        var area = areaOverride ?? plan.Area;
        ScheduleCalculationResult calculation;
        try
        {
            calculation = await _calculationService
                .CalculateAsync(configured, plan.ProposedConfig, cancellationToken, area)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            calculation = CancelledCalculation();
        }

        var targetVersionId = calculation.Version?.VersionId ?? configured.VersionId;
        await _workspace
            .SaveAiRequestAsync(
                targetVersionId,
                normalizedText,
                SerializePlan(plan, result.RawJson),
                "command",
                CancellationToken.None
            )
            .ConfigureAwait(false);
        return new AiCommandApplyOutcome(
            plan.PeriodId,
            targetVersionId,
            calculation.Version is not null,
            calculation.Status,
            calculation.Report,
            calculation.VerificationFindings,
            plan.AssignmentEdits.Count,
            calculation.Request,
            normalizedText,
            calculation.Version is null ? null : !SameAssignments(originalAssignments, calculation.Version.Assignments),
            ConfigurationChanged: true
        );
    }

    public async Task<AiCommandApplyOutcome> ApplyRegenerationAsync(
        AiCommandResult result,
        string sourceText,
        RegenerationArea? areaOverride = null,
        CancellationToken cancellationToken = default
    )
    {
        var plan = RequireApplicable(result);
        var normalizedText = RequireSourceText(sourceText);
        if (plan.RulesChanged)
        {
            throw new DocumentOperationException(
                DocumentErrorCode.InvalidPlanningConfig,
                "rules_require_rule_regeneration"
            );
        }

        var original = await _workspace
            .GetScheduleAsync(plan.PeriodId, plan.VersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, plan.VersionId.ToString("D"));
        EnsureSourceUnchanged(plan, original);
        var originalAssignments = original.Assignments;
        var source = await ApplyAssignmentEditsAsync(original, plan, cancellationToken).ConfigureAwait(false);
        var area = areaOverride ?? plan.Area;
        ScheduleCalculationResult calculation;
        try
        {
            calculation = await _calculationService
                .CalculateAsync(source, source.Config, cancellationToken, area)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            calculation = CancelledCalculation();
        }

        var targetVersionId = calculation.Version?.VersionId ?? source.VersionId;
        await _workspace
            .SaveAiRequestAsync(
                targetVersionId,
                normalizedText,
                SerializePlan(plan, result.RawJson),
                "command",
                CancellationToken.None
            )
            .ConfigureAwait(false);
        return new AiCommandApplyOutcome(
            plan.PeriodId,
            targetVersionId,
            calculation.Version is not null,
            calculation.Status,
            calculation.Report,
            calculation.VerificationFindings,
            plan.AssignmentEdits.Count,
            calculation.Request,
            normalizedText,
            calculation.Version is null ? null : !SameAssignments(originalAssignments, calculation.Version.Assignments)
        );
    }

    private static void EnsureSourceUnchanged(AiCommandPlan plan, ScheduleVersionView current)
    {
        if (
            !string.IsNullOrEmpty(plan.SourceFingerprint)
            && !string.Equals(ScheduleFingerprint.Compute(current), plan.SourceFingerprint, StringComparison.Ordinal)
        )
        {
            throw new DocumentOperationException(DocumentErrorCode.VersionChanged, plan.VersionId.ToString("D"));
        }
    }

    private static string RequireSourceText(string sourceText)
    {
        if (!AiTextPolicy.TryNormalize(sourceText, out var normalized))
        {
            throw new ArgumentException("The source text is empty or too long.", nameof(sourceText));
        }

        return normalized;
    }

    private static ScheduleCalculationResult CancelledCalculation()
    {
        return new ScheduleCalculationResult(
            OptimizationStatus.Cancelled,
            new SolverReport(OptimizationStatus.Cancelled, 0, 0, 0, null, [], 0),
            [],
            null
        );
    }

    private async Task<ScheduleVersionView> ApplyAssignmentEditsAsync(
        ScheduleVersionView source,
        AiCommandPlan plan,
        CancellationToken cancellationToken
    )
    {
        if (plan.AssignmentEdits.Count == 0)
        {
            return source;
        }

        var edits = plan
            .AssignmentEdits.Select(edit => new ScheduleAssignmentEdit(edit.EmployeeId, edit.Date, edit.Assignment))
            .ToArray();
        var expectedSourceFingerprint = string.IsNullOrWhiteSpace(plan.SourceFingerprint)
            ? null
            : plan.SourceFingerprint;
        return await _workspace
            .SetAssignmentsAsync(source.VersionId, edits, cancellationToken, expectedSourceFingerprint)
            .ConfigureAwait(false);
    }

    private static bool SameAssignments(
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> left,
        IReadOnlyDictionary<(Guid EmployeeId, DateOnly Date), ScheduleAssignment> right
    )
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var value) || value != pair.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static AiCommandPlan RequireApplicable(AiCommandResult result)
    {
        if (!result.CanApply || result.Plan is null)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "command_not_applicable");
        }

        return result.Plan;
    }

    public static string SerializePlan(AiCommandPlan plan, string rawJson)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Converters = { new JsonStringEnumConverter() },
        };
        return JsonSerializer.Serialize(
            new
            {
                schema = 1,
                periodId = plan.PeriodId,
                versionId = plan.VersionId,
                year = plan.Year,
                month = plan.Month,
                assignmentEdits = plan
                    .AssignmentEdits.Select(edit => new
                    {
                        employeeId = edit.EmployeeId,
                        date = edit.Date.ToString("yyyy-MM-dd"),
                        assignment = edit.Assignment,
                    })
                    .ToArray(),
                proposedConfig = plan.ProposedConfig,
                rulesChanged = plan.RulesChanged,
                area = plan.Area,
                regenerate = plan.Regenerate,
                modelOutput = rawJson,
            },
            options
        );
    }
}
