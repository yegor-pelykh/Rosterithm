using System.Globalization;
using System.Text;
using Rosterithm.Domain.Employees;
using Rosterithm.Domain.Scheduling;

namespace Rosterithm.AI.Interpretation;

internal static class AiPromptFormatting
{
    internal static DateOnly AppendContextHeader(
        StringBuilder sb,
        string periodLabel,
        int year,
        int month,
        DateOnly today,
        string? collectiveName
    )
    {
        var periodStart = new DateOnly(year, month, 1);
        sb.Append(periodLabel)
            .Append(": ")
            .Append(year.ToString("0000", CultureInfo.InvariantCulture))
            .Append('-')
            .Append(month.ToString("00", CultureInfo.InvariantCulture))
            .Append(" (")
            .Append(periodStart.ToString("MMMM yyyy", CultureInfo.InvariantCulture))
            .Append("). Today: ")
            .Append(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            .Append(".\n");
        AppendCollective(sb, collectiveName);
        return periodStart;
    }

    internal static void AppendEmployees(StringBuilder sb, IReadOnlyList<Employee> activeEmployees)
    {
        sb.Append("Employees (name - position):\n");
        foreach (var employee in activeEmployees)
        {
            AppendEmployeeLine(sb, employee);
            sb.Append('\n');
        }
    }

    internal static void AppendEmployees(
        StringBuilder sb,
        IReadOnlyList<Employee> activeEmployees,
        IReadOnlyDictionary<Guid, VersionEmployee> rosterByEmployee,
        DateOnly periodStart,
        DateOnly periodEnd
    )
    {
        sb.Append("Employees (name - position):\n");
        foreach (var employee in activeEmployees)
        {
            AppendEmployeeLine(sb, employee);
            if (
                rosterByEmployee.TryGetValue(employee.Id, out var rosterEmployee)
                && (rosterEmployee.AvailableFrom > periodStart || rosterEmployee.AvailableTo < periodEnd)
            )
            {
                sb.Append(" (available ")
                    .Append(rosterEmployee.AvailableFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    .Append("..")
                    .Append(rosterEmployee.AvailableTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    .Append(')');
            }

            sb.Append('\n');
        }
    }

    private static void AppendCollective(StringBuilder sb, string? collectiveName)
    {
        if (!string.IsNullOrWhiteSpace(collectiveName))
        {
            sb.Append("Collective: ").Append(collectiveName.Trim()).Append(".\n");
        }
    }

    private static void AppendEmployeeLine(StringBuilder sb, Employee employee)
    {
        sb.Append("- ")
            .Append(employee.LastName)
            .Append(' ')
            .Append(employee.FirstName)
            .Append(" - ")
            .Append(employee.Position);
    }
}
