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
        if (!PlanningConfigValidator.TryValidate(config, source.Year, source.Month, rosterIds, out var configError))
        {
            throw new DocumentOperationException(DocumentErrorCode.InvalidPlanningConfig, configError.ToString());
        }

        var sourceFingerprint = ScheduleFingerprint.Compute(source);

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

        ScheduleOptimizationRequest? request = null;
        try
        {
            context ??= await _contextService
                .BuildAsync(source.Year, source.Month, source.Roster, cancellationToken)
                .ConfigureAwait(false);

            var existingNonWorking = source
                .Assignments.Where(pair => pair.Value.Status != AssignmentStatus.Work)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            request = new ScheduleOptimizationRequest(
                source.Year,
                source.Month,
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
                        null,
                        request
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
                cancellationToken.ThrowIfCancellationRequested();
                var currentSource = await _workspace
                    .GetScheduleAsync(source.PeriodId, source.VersionId, cancellationToken)
                    .ConfigureAwait(false);
                if (currentSource is null)
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.VersionNotFound,
                        source.VersionId.ToString("D")
                    );
                }

                if (
                    !string.Equals(
                        ScheduleFingerprint.Compute(currentSource),
                        sourceFingerprint,
                        StringComparison.Ordinal
                    )
                )
                {
                    throw new DocumentOperationException(
                        DocumentErrorCode.VersionChanged,
                        source.VersionId.ToString("D")
                    );
                }

                var contextInfo = context.HasSource
                    ? new ScheduleContextInfo(context.SourceVersionId, context.SourceFingerprint)
                    : ScheduleContextInfo.Empty;
                var version = await _workspace
                    .CreateSolverProposalAsync(
                        source.VersionId,
                        config,
                        result.WorkAssignments,
                        report,
                        contextInfo,
                        cancellationToken,
                        sourceFingerprint
                    )
                    .ConfigureAwait(false);
                return new ScheduleCalculationResult(result.Status, report, [], version, request);
            }

            var infeasibilityReasons =
                result.Status == OptimizationStatus.Infeasible
                    ? await InfeasibilityAnalyzer
                        .AnalyzeAsync(request, _optimizer, cancellationToken)
                        .ConfigureAwait(false)
                    : null;
            var nonSuccessReport = new SolverReport(
                result.Status,
                objective,
                bound,
                wallTime,
                result.Fairness,
                result.SoftViolations,
                result.VerificationFindings.Count,
                result.ErrorMessage,
                infeasibilityReasons
            );
            return new ScheduleCalculationResult(
                result.Status,
                nonSuccessReport,
                result.VerificationFindings,
                null,
                request
            );
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ScheduleCalculationResult(
                OptimizationStatus.Cancelled,
                new SolverReport(OptimizationStatus.Cancelled, 0, 0, 0, null, [], 0),
                [],
                null,
                request
            );
        }
    }
}
