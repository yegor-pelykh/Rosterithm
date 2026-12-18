using Rosterithm.Application.Documents;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public static class AiTextPolicy
{
    public const int MaxTextLength = 4000;

    public static bool TryNormalize(string? text, out string normalized)
    {
        normalized = (text ?? string.Empty).Trim();
        return normalized.Length > 0 && normalized.Length <= MaxTextLength;
    }
}

public sealed class AiScheduleGenerationService
{
    private readonly DocumentWorkspace _workspace;
    private readonly IScheduleDescriptionInterpreter _interpreter;
    private readonly ScheduleCalculationService _calculationService;

    public AiScheduleGenerationService(
        DocumentWorkspace workspace,
        IScheduleDescriptionInterpreter interpreter,
        ScheduleCalculationService calculationService
    )
    {
        _workspace = workspace;
        _interpreter = interpreter;
        _calculationService = calculationService;
    }

    public async Task<AiInterpretationResult> InterpretAsync(
        int year,
        int month,
        string text,
        CancellationToken cancellationToken = default
    )
    {
        if (year is < 2000 or > 2100 || month is < 1 or > 12)
        {
            throw new ArgumentOutOfRangeException(nameof(year), "Period is out of range.");
        }

        if (!AiTextPolicy.TryNormalize(text, out var normalizedText))
        {
            var code = (text ?? string.Empty).Trim().Length == 0 ? "empty_text" : "text_too_long";
            return new AiInterpretationResult(null, [new AiClarification(code)], [], string.Empty);
        }

        var periods = await _workspace.GetPeriodsAsync(cancellationToken).ConfigureAwait(false);
        if (periods.Any(period => period.Year == year && period.Month == month))
        {
            throw new DocumentOperationException(DocumentErrorCode.PeriodAlreadyExists, $"{year}-{month:00}");
        }

        var employees = await _workspace
            .GetEmployeesAsync(includeArchived: false, cancellationToken)
            .ConfigureAwait(false);
        if (employees.Count == 0)
        {
            return new AiInterpretationResult(null, [new AiClarification("no_employees")], [], string.Empty);
        }

        var context = new AiInterpretationContext
        {
            Year = year,
            Month = month,
            CollectiveName = _workspace.Current?.Collective.Name ?? string.Empty,
            Employees = employees,
            BaseConfig = PlanningConfig.CreateDefault(),
            Today = DateOnly.FromDateTime(DateTime.Today),
        };
        return await _interpreter.InterpretAsync(context, normalizedText, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiGenerationOutcome> GenerateAsync(
        AiInterpretedPlan plan,
        string sourceText,
        string rawModelOutput,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (!AiTextPolicy.TryNormalize(sourceText, out var normalizedText))
        {
            throw new ArgumentException("The source text is empty or too long.", nameof(sourceText));
        }

        var periods = await _workspace.GetPeriodsAsync(cancellationToken).ConfigureAwait(false);
        if (periods.Any(period => period.Year == plan.Year && period.Month == plan.Month))
        {
            throw new DocumentOperationException(DocumentErrorCode.PeriodAlreadyExists, $"{plan.Year}-{plan.Month:00}");
        }

        var activeEmployees = await _workspace
            .GetEmployeesAsync(includeArchived: false, cancellationToken)
            .ConfigureAwait(false);
        var activeIds = activeEmployees.Select(employee => employee.Id).ToHashSet();
        if (!PlanningConfigValidator.TryValidate(plan.Config, activeIds, out var configError))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, configError.ToString());
        }

        if (plan.Absences.Any(absence => !activeIds.Contains(absence.EmployeeId)))
        {
            throw new DocumentOperationException(DocumentErrorCode.RosterEmployeeNotFound);
        }

        var draft = await _workspace.CreatePeriodAsync(plan.Year, plan.Month, cancellationToken).ConfigureAwait(false);
        await _workspace.SavePlanningConfigAsync(draft.VersionId, plan.Config, cancellationToken).ConfigureAwait(false);

        var periodStart = ScheduleValidator.GetPeriodStart(plan.Year, plan.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(plan.Year, plan.Month).AddDays(-1);
        foreach (var absence in plan.Absences)
        {
            var from = absence.From < periodStart ? periodStart : absence.From;
            var to = absence.To > periodEnd ? periodEnd : absence.To;
            for (var date = from; date <= to; date = date.AddDays(1))
            {
                await _workspace
                    .SetAssignmentAsync(
                        draft.VersionId,
                        absence.EmployeeId,
                        date,
                        ScheduleAssignment.NonWorking(absence.Status),
                        cancellationToken
                    )
                    .ConfigureAwait(false);
            }
        }

        var updated = await _workspace
            .GetScheduleAsync(draft.PeriodId, draft.VersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new DocumentOperationException(DocumentErrorCode.VersionNotFound, draft.VersionId.ToString("D"));

        var calculation = await _calculationService
            .CalculateAsync(updated, plan.Config, cancellationToken)
            .ConfigureAwait(false);
        var targetVersionId = calculation.Version?.VersionId ?? draft.VersionId;
        var interpretationJson = AiPlanSerializer.Serialize(plan, rawModelOutput);
        // The calculation may have ended in Cancelled; the draft and its AI request are still persisted
        // regardless of the cancelled token so that reopening the dialog result keeps the source.
        await _workspace
            .SaveAiRequestAsync(
                targetVersionId,
                normalizedText,
                interpretationJson,
                "generation",
                CancellationToken.None
            )
            .ConfigureAwait(false);

        return new AiGenerationOutcome(
            draft.PeriodId,
            targetVersionId,
            calculation.Version is not null,
            calculation.Status,
            calculation.Report,
            calculation.VerificationFindings
        );
    }
}
