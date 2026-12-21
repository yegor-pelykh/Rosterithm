using System.Globalization;
using Rosterithm.Application.Scheduling;
using Rosterithm.Domain.Planning;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.Application.AI;

public sealed class ScheduleDiagnosisService
{
    private const int MaxCauses = 8;
    private const int MaxSuggestions = 6;

    private readonly IScheduleDiagnosisInterpreter _interpreter;
    private readonly IScheduleCommandHelpInterpreter _commandHelpInterpreter;
    private readonly IScheduleOptimizer _optimizer;

    public ScheduleDiagnosisService(
        IScheduleDiagnosisInterpreter interpreter,
        IScheduleCommandHelpInterpreter commandHelpInterpreter,
        IScheduleOptimizer optimizer
    )
    {
        _interpreter = interpreter;
        _commandHelpInterpreter = commandHelpInterpreter;
        _optimizer = optimizer;
    }

    public async Task<ScheduleDiagnosisResult> ExplainCommandAsync(
        CommandHelpContext context,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        var candidate = await _commandHelpInterpreter.ExplainAsync(context, cancellationToken).ConfigureAwait(false);
        if (candidate is null)
        {
            return new ScheduleDiagnosisResult(false, [], [], "invalid_model_output");
        }

        var causes = candidate
            .Causes.Where(cause => !string.IsNullOrWhiteSpace(cause.Title))
            .Select(cause => new ScheduleDiagnosisCause(
                DiagnosisTextHumanizer.Humanize(cause.Title, context.Language).Trim(),
                DiagnosisTextHumanizer.Humanize(cause.Explanation, context.Language).Trim()
            ))
            .Take(MaxCauses)
            .ToArray();
        var suggestions = candidate
            .Suggestions.Where(suggestion =>
                !string.IsNullOrWhiteSpace(suggestion.Title) && !string.IsNullOrWhiteSpace(suggestion.Description)
            )
            .Select(suggestion => new ScheduleDiagnosisSuggestion(
                DiagnosisTextHumanizer.Humanize(suggestion.Title, context.Language).Trim(),
                DiagnosisTextHumanizer.Humanize(suggestion.Description, context.Language).Trim(),
                false
            ))
            .Take(MaxSuggestions)
            .ToArray();
        if (causes.Length == 0 && suggestions.Length == 0)
        {
            return new ScheduleDiagnosisResult(false, [], [], "empty_diagnosis");
        }

        return new ScheduleDiagnosisResult(true, causes, suggestions);
    }

    public async Task<ScheduleDiagnosisResult> DiagnoseAsync(
        ScheduleDiagnosisContext context,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        var candidate = await _interpreter.DiagnoseAsync(context, cancellationToken).ConfigureAwait(false);
        if (candidate is null)
        {
            return new ScheduleDiagnosisResult(false, [], [], "invalid_model_output");
        }

        var causes = candidate
            .Causes.Where(cause => !string.IsNullOrWhiteSpace(cause.Title))
            .Select(cause => new ScheduleDiagnosisCause(
                DiagnosisTextHumanizer.Humanize(cause.Title, context.Language).Trim(),
                DiagnosisTextHumanizer.Humanize(cause.Explanation, context.Language).Trim()
            ))
            .Take(MaxCauses)
            .ToArray();
        if (causes.Length == 0 && candidate.Suggestions.Count == 0)
        {
            return new ScheduleDiagnosisResult(false, [], [], "empty_diagnosis");
        }

        var suggestions = new List<ScheduleDiagnosisSuggestion>();
        using var probeBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeBudget.CancelAfter(TimeSpan.FromSeconds(12));
        var processed = 0;
        foreach (var draft in candidate.Suggestions)
        {
            if (processed >= MaxSuggestions)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(draft.Title) || string.IsNullOrWhiteSpace(draft.Description))
            {
                continue;
            }

            processed++;
            var title = DiagnosisTextHumanizer.Humanize(draft.Title, context.Language).Trim();
            var description = DiagnosisTextHumanizer.Humanize(draft.Description, context.Language).Trim();
            if (draft.Type == ScheduleDiagnosisSuggestionType.Other)
            {
                suggestions.Add(new ScheduleDiagnosisSuggestion(title, description, false));
                continue;
            }

            if (
                !ScheduleDiagnosisSuggestionValidator.TryCreateProbe(
                    context.Request,
                    draft,
                    out var probeRequest,
                    out _
                )
            )
            {
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (probeBudget.IsCancellationRequested)
            {
                suggestions.Add(new ScheduleDiagnosisSuggestion(title, description, false));
                continue;
            }

            OptimizationResult probeResult;
            try
            {
                probeResult = await _optimizer.OptimizeAsync(probeRequest, probeBudget.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                suggestions.Add(new ScheduleDiagnosisSuggestion(title, description, false));
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (probeResult.Status == OptimizationStatus.Infeasible)
            {
                // The solver disproved this suggestion for the original request.
                continue;
            }

            var confirmed =
                probeResult.Status is OptimizationStatus.Optimal or OptimizationStatus.Feasible
                && probeResult.VerificationFindings.Count == 0;
            suggestions.Add(new ScheduleDiagnosisSuggestion(title, description, confirmed));
        }

        if (causes.Length == 0 && suggestions.Count == 0)
        {
            return new ScheduleDiagnosisResult(false, [], [], "no_valid_findings");
        }

        return new ScheduleDiagnosisResult(true, causes, suggestions);
    }
}

internal static class ScheduleDiagnosisSuggestionValidator
{
    private static readonly string[] RuleTargets =
    [
        "minHours",
        "maxHours",
        "minDailyHours",
        "maxDailyHours",
        "minDays",
        "maxDays",
        "maxConsecutiveDays",
        "minRestHours",
        "minRestDays",
    ];

    internal static bool TryCreateProbe(
        ScheduleOptimizationRequest request,
        ScheduleDiagnosisSuggestionDraft suggestion,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        switch (suggestion.Type)
        {
            case ScheduleDiagnosisSuggestionType.SetRule:
                return TrySetRule(request, suggestion, remove: false, out probe, out error);
            case ScheduleDiagnosisSuggestionType.RemoveRule:
                return TrySetRule(request, suggestion, remove: true, out probe, out error);
            case ScheduleDiagnosisSuggestionType.SetDemandMinStaff:
                return TrySetDemandStaff(request, suggestion, minimum: true, out probe, out error);
            case ScheduleDiagnosisSuggestionType.SetDemandMaxStaff:
                return TrySetDemandStaff(request, suggestion, minimum: false, out probe, out error);
            case ScheduleDiagnosisSuggestionType.RemovePosition:
                return TryRemovePosition(request, suggestion, out probe, out error);
            case ScheduleDiagnosisSuggestionType.RemoveCycle:
                return TryRemoveCycle(request, suggestion, out probe, out error);
            case ScheduleDiagnosisSuggestionType.RemoveJointRule:
                return TryRemoveJointRule(request, suggestion, out probe, out error);
            case ScheduleDiagnosisSuggestionType.SetAvailability:
                return TrySetAvailability(request, suggestion, out probe, out error);
            case ScheduleDiagnosisSuggestionType.FullRegeneration:
                return TryFullRegeneration(request, out probe, out error);
            default:
                error = "unsupported_suggestion";
                return false;
        }
    }

    private static bool TrySetRule(
        ScheduleOptimizationRequest request,
        ScheduleDiagnosisSuggestionDraft suggestion,
        bool remove,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        var target = (suggestion.Target ?? string.Empty).Trim();
        target = RuleTargets.FirstOrDefault(candidate =>
            string.Equals(candidate, target, StringComparison.OrdinalIgnoreCase)
        ) ?? string.Empty;
        if (target.Length == 0)
        {
            error = "unknown_rule_target";
            return false;
        }

        var rules = request.Config.Rules;
        try
        {
            if (remove)
            {
                rules = target switch
                {
                    "minHours" => rules with { MinWorkMinutes = null },
                    "maxHours" => rules with { MaxWorkMinutes = null },
                    "minDailyHours" => rules with { MinDailyWorkMinutes = null },
                    "maxDailyHours" => rules with { MaxDailyWorkMinutes = null },
                    "minDays" => rules with { MinWorkDays = null },
                    "maxDays" => rules with { MaxWorkDays = null },
                    "maxConsecutiveDays" => rules with { MaxConsecutiveDays = null },
                    "minRestHours" or "minRestDays" => rules with { MinRestMinutes = 0 },
                    _ => rules,
                };
            }
            else
            {
                if (suggestion.Number is not double number || !double.IsFinite(number))
                {
                    error = "rule_number_missing";
                    return false;
                }

                rules = target switch
                {
                    "minHours" => rules with { MinWorkMinutes = ConvertHoursToMinutes(number, 31 * 1440) },
                    "maxHours" => rules with { MaxWorkMinutes = ConvertHoursToMinutes(number, 31 * 1440) },
                    "minDailyHours" => rules with { MinDailyWorkMinutes = ConvertHoursToMinutes(number, 1440) },
                    "maxDailyHours" => rules with { MaxDailyWorkMinutes = ConvertHoursToMinutes(number, 1440) },
                    "minDays" => rules with { MinWorkDays = ConvertDays(number) },
                    "maxDays" => rules with { MaxWorkDays = ConvertDays(number) },
                    "maxConsecutiveDays" => rules with { MaxConsecutiveDays = ConvertConsecutiveDays(number) },
                    "minRestHours" => rules with
                    {
                        MinRestMinutes = ConvertRestMinutes(number, MinRestUnit.Hours),
                        MinRestUnit = MinRestUnit.Hours,
                    },
                    "minRestDays" => rules with
                    {
                        MinRestMinutes = ConvertRestMinutes(number, MinRestUnit.Days),
                        MinRestUnit = MinRestUnit.Days,
                    },
                    _ => rules,
                };
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            error = "rule_value_out_of_range";
            return false;
        }

        if (Equals(rules, request.Config.Rules))
        {
            error = "no_change";
            return false;
        }

        var config = request.Config with { Rules = rules };
        if (!PlanningConfigValidator.TryValidate(config, request.Year, request.Month, RosterIds(request), out _))
        {
            error = "invalid_config_after_change";
            return false;
        }

        return ScheduleDiagnosticProbes.TryApplyProbe(request, _ => config, null, out probe);
    }

    private static bool TrySetDemandStaff(
        ScheduleOptimizationRequest request,
        ScheduleDiagnosisSuggestionDraft suggestion,
        bool minimum,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        if (
            suggestion.Number is not double raw
            || !double.IsFinite(raw)
            || Math.Abs(raw - Math.Round(raw)) > 1e-6
            || raw is < 0 or > 1000
        )
        {
            error = "invalid_staff_value";
            return false;
        }

        var value = (int)Math.Round(raw);
        var changed = false;
        DemandDay Change(DemandDay day)
        {
            if (minimum)
            {
                var next = Math.Min(day.MinStaff, value);
                if (next != day.MinStaff)
                {
                    changed = true;
                    return day with { MinStaff = next };
                }
            }
            else
            {
                var next = Math.Max(day.MaxStaff, value);
                if (next >= day.MinStaff && next != day.MaxStaff)
                {
                    changed = true;
                    return day with { MaxStaff = next };
                }
            }

            return day;
        }

        var demand = request.Config.Demand;
        var relaxed = demand with
        {
            Weekdays = demand
                .Weekdays.Select(item => item.Demand.IsWorking ? item with { Demand = Change(item.Demand) } : item)
                .ToArray(),
            Exceptions = demand
                .Exceptions.Select(item => item.Demand.IsWorking ? item with { Demand = Change(item.Demand) } : item)
                .ToArray(),
        };
        if (!changed)
        {
            error = "no_change";
            return false;
        }

        var config = request.Config with { Demand = relaxed };
        if (!PlanningConfigValidator.TryValidate(config, request.Year, request.Month, RosterIds(request), out _))
        {
            error = "invalid_config_after_change";
            return false;
        }

        return ScheduleDiagnosticProbes.TryApplyProbe(request, _ => config, null, out probe);
    }

    private static bool TryRemovePosition(
        ScheduleOptimizationRequest request,
        ScheduleDiagnosisSuggestionDraft suggestion,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        var position = (suggestion.Target ?? string.Empty).Trim();
        if (position.Length == 0)
        {
            error = "position_missing";
            return false;
        }

        var matches = request
            .Config.Demand.Positions.Where(item =>
                string.Equals(item.Position.Trim(), position, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        if (matches.Length != 1)
        {
            error = matches.Length == 0 ? "position_not_found" : "ambiguous_position";
            return false;
        }

        var config = request.Config with
        {
            Demand = request.Config.Demand with
            {
                Positions = request.Config.Demand.Positions.Except(matches).ToArray(),
            },
        };
        return ScheduleDiagnosticProbes.TryApplyProbe(request, _ => config, null, out probe);
    }

    private static bool TryRemoveCycle(
        ScheduleOptimizationRequest request,
        ScheduleDiagnosisSuggestionDraft suggestion,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        if (!TryResolveUniqueEmployee(request, suggestion.Employee, out var employee))
        {
            error = "employee_not_found_or_ambiguous";
            return false;
        }

        var cycles = request.Config.Cycles.Where(cycle => cycle.EmployeeId != employee.EmployeeId).ToArray();
        if (cycles.Length == request.Config.Cycles.Count)
        {
            error = "cycle_not_found";
            return false;
        }

        var config = request.Config with { Cycles = cycles };
        return ScheduleDiagnosticProbes.TryApplyProbe(request, _ => config, null, out probe);
    }

    private static bool TryRemoveJointRule(
        ScheduleOptimizationRequest request,
        ScheduleDiagnosisSuggestionDraft suggestion,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        if (
            !TryResolveUniqueEmployee(request, suggestion.Employee, out var first)
            || !TryResolveUniqueEmployee(request, suggestion.SecondEmployee, out var second)
            || first.EmployeeId == second.EmployeeId
        )
        {
            error = "employees_not_found_or_ambiguous";
            return false;
        }

        var rules = request
            .Config.JointRules.Where(rule =>
                !(
                    (rule.FirstEmployeeId == first.EmployeeId && rule.SecondEmployeeId == second.EmployeeId)
                    || (rule.FirstEmployeeId == second.EmployeeId && rule.SecondEmployeeId == first.EmployeeId)
                )
            )
            .ToArray();
        if (rules.Length == request.Config.JointRules.Count)
        {
            error = "joint_rule_not_found";
            return false;
        }

        var config = request.Config with { JointRules = rules };
        return ScheduleDiagnosticProbes.TryApplyProbe(request, _ => config, null, out probe);
    }

    private static bool TrySetAvailability(
        ScheduleOptimizationRequest request,
        ScheduleDiagnosisSuggestionDraft suggestion,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        if (!TryResolveUniqueEmployee(request, suggestion.Employee, out var employee))
        {
            error = "employee_not_found_or_ambiguous";
            return false;
        }

        if (!TryParseDate(suggestion.Date, out var from) || !TryParseDate(suggestion.DateTo, out var to) || from > to)
        {
            error = "availability_dates_invalid";
            return false;
        }

        var periodStart = ScheduleValidator.GetPeriodStart(request.Year, request.Month);
        var periodEnd = ScheduleValidator.GetPeriodEndExclusive(request.Year, request.Month).AddDays(-1);
        if (from < periodStart || to > periodEnd)
        {
            error = "availability_dates_outside_period";
            return false;
        }

        if (from == employee.AvailableFrom && to == employee.AvailableTo)
        {
            error = "no_change";
            return false;
        }

        var roster = request
            .Roster.Select(item =>
                item.EmployeeId == employee.EmployeeId ? item with { AvailableFrom = from, AvailableTo = to } : item
            )
            .ToArray();
        return ScheduleDiagnosticProbes.TryApplyProbe(
            request,
            null,
            current => current with { Roster = roster },
            out probe
        );
    }

    private static bool TryFullRegeneration(
        ScheduleOptimizationRequest request,
        out ScheduleOptimizationRequest probe,
        out string error
    )
    {
        probe = request;
        error = string.Empty;
        if (request.Area is null)
        {
            error = "already_full_regeneration";
            return false;
        }

        return ScheduleDiagnosticProbes.TryApplyProbe(
            request,
            null,
            current => current with { Area = null, SourceAssignments = null },
            out probe
        );
    }

    private static bool TryResolveUniqueEmployee(
        ScheduleOptimizationRequest request,
        string? name,
        out VersionEmployee employee
    )
    {
        employee = null!;
        var query = (name ?? string.Empty).Trim();
        if (query.Length == 0)
        {
            return false;
        }

        var matches = request
            .Roster.Where(item => string.Equals(item.DisplayName.Trim(), query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length != 1)
        {
            return false;
        }

        employee = matches[0];
        return true;
    }

    private static HashSet<Guid> RosterIds(ScheduleOptimizationRequest request) =>
        request.Roster.Select(employee => employee.EmployeeId).ToHashSet();

    private static int ConvertHoursToMinutes(double hours, int maxMinutes)
    {
        if (!double.IsFinite(hours) || hours <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hours));
        }

        var minutes = Math.Round(hours * 60d);
        if (Math.Abs(hours * 60d - minutes) > 1e-6 || ((int)minutes) % 30 != 0 || minutes <= 0 || minutes > maxMinutes)
        {
            throw new ArgumentOutOfRangeException(nameof(hours));
        }

        return (int)minutes;
    }

    private static int ConvertDays(double days)
    {
        var rounded = (int)Math.Round(days);
        if (days is < 1 or > 31 || Math.Abs(days - rounded) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(days));
        }

        return rounded;
    }

    private static int ConvertConsecutiveDays(double days)
    {
        var rounded = (int)Math.Round(days);
        if (days is < 1 or > 60 || Math.Abs(days - rounded) > 1e-6)
        {
            throw new ArgumentOutOfRangeException(nameof(days));
        }

        return rounded;
    }

    private static int ConvertRestMinutes(double value, MinRestUnit unit)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        var minutes = Math.Round(unit == MinRestUnit.Days ? value * 1440d : value * 60d);
        if (
            Math.Abs((unit == MinRestUnit.Days ? value * 1440d : value * 60d) - minutes) > 1e-6
            || ((int)minutes) % 30 != 0
            || minutes > 7 * 1440
        )
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        return (int)minutes;
    }

    private static bool TryParseDate(string? value, out DateOnly date)
    {
        return DateOnly.TryParseExact(
            (value ?? string.Empty).Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date
        );
    }
}
