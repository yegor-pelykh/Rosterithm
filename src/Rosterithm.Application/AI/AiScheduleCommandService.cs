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
        if (plan.AssignmentEdits.Count == 0)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidAssignment, "no_assignment_edits");
        }

        var currentVersionId = plan.VersionId;
        var applied = 0;
        foreach (var edit in plan.AssignmentEdits)
        {
            var updated = await _workspace
                .SetAssignmentAsync(currentVersionId, edit.EmployeeId, edit.Date, edit.Assignment, cancellationToken)
                .ConfigureAwait(false);
            currentVersionId = updated.VersionId;
            applied++;
        }

        await _workspace
            .SaveAiRequestAsync(
                currentVersionId,
                sourceText.Trim(),
                SerializePlan(plan, result.RawJson),
                "command",
                CancellationToken.None
            )
            .ConfigureAwait(false);
        return new AiCommandApplyOutcome(plan.PeriodId, currentVersionId, false, null, null, [], applied);
    }

    public async Task<AiCommandApplyOutcome> ApplyRulesAndRegenerateAsync(
        AiCommandResult result,
        string sourceText,
        RegenerationArea? areaOverride = null,
        CancellationToken cancellationToken = default
    )
    {
        var plan = RequireApplicable(result);
        if (!plan.RulesChanged)
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, "no_config_changes");
        }

        var source = await _workspace
            .GetScheduleAsync(plan.PeriodId, plan.VersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, plan.VersionId.ToString("D"));
        var area = areaOverride ?? plan.Area;
        var calculation = await _calculationService
            .CalculateAsync(source, plan.ProposedConfig, cancellationToken, area)
            .ConfigureAwait(false);
        var targetVersionId = calculation.Version?.VersionId ?? source.VersionId;
        await _workspace
            .SaveAiRequestAsync(
                targetVersionId,
                sourceText.Trim(),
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
            0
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
        var source = await _workspace
            .GetScheduleAsync(plan.PeriodId, plan.VersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, plan.VersionId.ToString("D"));
        var area = areaOverride ?? plan.Area;
        var calculation = await _calculationService
            .CalculateAsync(source, source.Config, cancellationToken, area)
            .ConfigureAwait(false);
        var targetVersionId = calculation.Version?.VersionId ?? source.VersionId;
        await _workspace
            .SaveAiRequestAsync(
                targetVersionId,
                sourceText.Trim(),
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
            0
        );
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
