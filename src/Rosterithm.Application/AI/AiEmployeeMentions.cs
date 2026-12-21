using System.Text.RegularExpressions;
using Rosterithm.Domain.Employees;

namespace Rosterithm.Application.AI;

internal sealed record AmbiguousEmployeeGroup(string Key, Employee[] Members);

internal static class AiEmployeeMentions
{
    public static List<AmbiguousEmployeeGroup> FindAndReportAmbiguousGroups(
        string instruction,
        IReadOnlyList<Employee> employees,
        Action<string, string, IReadOnlyList<string>?> addClarification
    )
    {
        var groups = FindAmbiguousGroups(instruction, employees);
        foreach (var group in groups)
        {
            addClarification(
                "ambiguous_employee",
                group.Key,
                group.Members.Select(employee => employee.DisplayName).Distinct(StringComparer.Ordinal).ToArray()
            );
        }

        return groups;
    }

    public static List<AmbiguousEmployeeGroup> FindAmbiguousGroups(
        string instruction,
        IReadOnlyList<Employee> employees
    )
    {
        var result = new List<AmbiguousEmployeeGroup>();
        var groups = employees
            .GroupBy(employee => employee.LastName.Trim(), StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1)
            .Concat(
                employees
                    .GroupBy(employee => employee.FirstName.Trim(), StringComparer.CurrentCultureIgnoreCase)
                    .Where(group => group.Count() > 1)
            );
        foreach (var group in groups)
        {
            var key = group.Key;
            var members = group.ToArray();
            if (key.Length == 0 || !ContainsBareMention(instruction, key, members))
            {
                continue;
            }

            result.Add(new AmbiguousEmployeeGroup(key, members));
        }

        return result;
    }

    private static bool ContainsBareMention(string text, string token, IReadOnlyList<Employee> members)
    {
        static string NormalizeName(string value) =>
            value.Trim().Replace('ё', 'е').Replace('Ё', 'Е').ToLowerInvariant();

        static string WordAt(string value, bool fromEnd)
        {
            var matches = Regex.Matches(value, @"[\p{L}'-]+");
            if (matches.Count == 0)
            {
                return string.Empty;
            }

            return matches[fromEnd ? matches.Count - 1 : 0].Value;
        }

        static bool WordMatchesName(string word, string name)
        {
            var normalizedWord = NormalizeName(word);
            var normalizedName = NormalizeName(name);
            if (normalizedWord.Length == 0 || normalizedName.Length == 0)
            {
                return false;
            }

            if (normalizedWord.StartsWith(normalizedName, StringComparison.Ordinal))
            {
                return true;
            }

            var stem = normalizedName.Length >= 4 ? normalizedName[..^1] : normalizedName;
            return stem.Length >= 3 && normalizedWord.StartsWith(stem, StringComparison.Ordinal);
        }

        var tokenIsSurname = members.Any(employee =>
            string.Equals(employee.LastName.Trim(), token, StringComparison.OrdinalIgnoreCase)
        );
        var neighborNames = members
            .Select(employee => (tokenIsSurname ? employee.FirstName : employee.LastName).Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(name => name.Length)
            .ToArray();
        var candidates = new List<string> { token };
        if (token.Length >= 4)
        {
            candidates.Add(token[..^1]);
        }

        foreach (var candidate in candidates.OrderByDescending(value => value.Length))
        {
            var index = 0;
            while ((index = text.IndexOf(candidate, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var beforeOk = index == 0 || !char.IsLetter(text[index - 1]);
                var afterIndex = index + candidate.Length;
                var suffixLength = 0;
                while (
                    afterIndex + suffixLength < text.Length
                    && char.IsLetter(text[afterIndex + suffixLength])
                    && suffixLength < 3
                )
                {
                    suffixLength++;
                }

                var afterOk =
                    afterIndex + suffixLength >= text.Length || !char.IsLetter(text[afterIndex + suffixLength]);
                if (beforeOk && afterOk)
                {
                    var mentionEnd = afterIndex + suffixLength;
                    var rest = text[mentionEnd..];
                    var before = text[..index];
                    var nextWord = WordAt(rest, fromEnd: false);
                    var previousWord = WordAt(before, fromEnd: true);
                    var isFullName = neighborNames.Any(name =>
                        WordMatchesName(nextWord, name) || WordMatchesName(previousWord, name)
                    );
                    if (!isFullName)
                    {
                        return true;
                    }
                }

                index += candidate.Length;
            }
        }

        return false;
    }
}
