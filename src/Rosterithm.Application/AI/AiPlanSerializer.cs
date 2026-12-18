using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rosterithm.Application.AI;

public static class AiPlanSerializer
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(AiInterpretedPlan plan, string rawModelOutput)
    {
        var document = new StoredInterpretation(
            1,
            plan.Year,
            plan.Month,
            plan.Config,
            plan.Absences.Select(absence => new StoredAbsence(
                    absence.EmployeeId,
                    absence.Status,
                    absence.From,
                    absence.To
                ))
                .ToArray(),
            rawModelOutput
        );
        return JsonSerializer.Serialize(document, SerializerOptions);
    }
}

public sealed record StoredInterpretation(
    int Schema,
    int Year,
    int Month,
    Rosterithm.Domain.Planning.PlanningConfig Config,
    IReadOnlyList<StoredAbsence> Absences,
    string ModelOutput
);

public sealed record StoredAbsence(
    Guid EmployeeId,
    Rosterithm.Domain.Scheduling.AssignmentStatus Status,
    DateOnly From,
    DateOnly To
);
