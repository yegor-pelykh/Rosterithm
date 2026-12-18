using Rosterithm.Application.Documents;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.Scheduling;

public sealed class ScheduleCalculationService
{
    private readonly DocumentWorkspace _workspace;
    private readonly IScheduleOptimizer _optimizer;
    private readonly ScheduleContextService _contextService;

    public ScheduleCalculationService(DocumentWorkspace workspace, IScheduleOptimizer optimizer)
    {
        _workspace = workspace;
        _optimizer = optimizer;
        _contextService = new ScheduleContextService(workspace);
    }

    /// <summary>
    /// Calculates a full or partial schedule. When <paramref name="area"/> is null (or covers the
    /// whole period) every cell is regenerated; otherwise cells outside the area stay fixed.
    /// The result is always a new proposal version; the source version is never modified here.
    /// </summary>
    public async Task<ScheduleCalculationResult> CalculateAsync(
        ScheduleVersionView source,
        PlanningConfig config,
        CancellationToken cancellationToken = default,
        RegenerationArea? area = null,
        ScheduleContext? context = null
    )
    {
        if (!source.IsEditable || source.IsArchived)
        {
            throw new DocumentOperationException(DocumentErrorCode.VersionNotEditable, source.VersionId.ToString("D"));
        }

        var rosterIds = source.Roster.Select(employee => employee.EmployeeId).ToHashSet();
        if (!PlanningConfigValidator.TryValidate(config, rosterIds, out var configError))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, configError.ToString());
        }

        RegenerationArea? effectiveArea = null;
        if (area is not null && !RegenerationAreaService.IsWholePeriod(source, area))
        {
            effectiveArea = RegenerationAreaService.Normalize(source, area);
            var boundaryConflicts = RegenerationAreaService.FindBoundaryConflicts(source, effectiveArea);
            if (boundaryConflicts.Count > 0)
            {
                throw new DocumentOperationException(
                    DocumentErrorCode.RegenerationBoundaryCrossed,
                    string.Join(
                        ";",
                        boundaryConflicts.Select(conflict =>
                            $"{conflict.EmployeeId:D}:{conflict.Date:yyyy-MM-dd}:{conflict.EndMinuteAfterMidnight}"
                        )
                    )
                );
            }
        }

        context ??= await _contextService
            .BuildAsync(source.Year, source.Month, source.Roster, cancellationToken)
            .ConfigureAwait(false);

        var existingNonWorking = source
            .Assignments.Where(pair => pair.Value.Status != AssignmentStatus.Work)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        var request = new ScheduleOptimizationRequest(
            source.Year,
            source.Month,
            source.Parameters,
            config,
            source.Roster,
            existingNonWorking,
            effectiveArea,
            source.Assignments,
            context
        );

        var result = await _optimizer.OptimizeAsync(request, cancellationToken).ConfigureAwait(false);
        var objective = double.IsFinite(result.Objective) ? result.Objective : 0;
        var bound = double.IsFinite(result.BestBound) ? result.BestBound : 0;
        var wallTime = double.IsFinite(result.WallTimeSeconds) ? result.WallTimeSeconds : 0;

        if (result.Status is OptimizationStatus.Optimal or OptimizationStatus.Feasible)
        {
            if (result.VerificationFindings.Count > 0)
            {
                var failedReport = new SolverReport(
                    OptimizationStatus.Error,
                    objective,
                    bound,
                    wallTime,
                    result.Fairness,
                    result.SoftViolations,
                    result.VerificationFindings.Count,
                    "verification_failed"
                );
                return new ScheduleCalculationResult(
                    OptimizationStatus.Error,
                    failedReport,
                    result.VerificationFindings,
                    null
                );
            }

            var report = new SolverReport(
                result.Status,
                objective,
                bound,
                wallTime,
                result.Fairness,
                result.SoftViolations,
                0
            );
            var contextInfo = context.HasSource
                ? new ScheduleContextInfo(context.SourceVersionId, context.SourceFingerprint, "applied")
                : ScheduleContextInfo.Empty;
            var version = await _workspace
                .CreateSolverProposalAsync(
                    source.VersionId,
                    config,
                    result.WorkAssignments,
                    report,
                    contextInfo,
                    cancellationToken
                )
                .ConfigureAwait(false);
            return new ScheduleCalculationResult(result.Status, report, [], version);
        }

        var nonSuccessReport = new SolverReport(
            result.Status,
            objective,
            bound,
            wallTime,
            result.Fairness,
            result.SoftViolations,
            result.VerificationFindings.Count,
            result.ErrorMessage
        );
        return new ScheduleCalculationResult(result.Status, nonSuccessReport, result.VerificationFindings, null);
    }
}
