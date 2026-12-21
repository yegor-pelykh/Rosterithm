using System.Text.RegularExpressions;

namespace Rosterithm.Application.AI;

internal static class AiInstructionText
{
    private static readonly Regex SentenceSplitRegex = new(
        @"[\n\r;]|(?<!\d)\.|\.(?!\d)",
        RegexOptions.CultureInvariant
    );

    private static readonly Regex ClauseSplitRegex = new(
        @"(?:(?<!\d),|,(?!\d))|[\n\r;]|(?<!\d)\.|\.(?!\d)",
        RegexOptions.CultureInvariant
    );

    private static readonly Regex HeadcountNounRegex = new(
        @"(?:сотрудник|человек|люд|працівник|особ|employee|people|staff|persons?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex DayMonthDateRegex = new(
        @"(?<!\d)\d{1,2}\s+(?:январ|феврал|март|апрел|ма[йя]|июн|июл|август|сентябр|октябр|ноябр|декабр|січ|лют|берез|квіт|трав|черв|лип|серп|вер|жовт|листопад|гру|january|february|march|april|may|june|july|august|september|october|november|december)(?![\p{L}])|(?<!\d)\d{4}-\d{2}-\d{2}(?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex ClockTimeRegex = new(
        @"(?<!\d)(?:24:00|(?:[01]?\d|2[0-3]):[0-5]\d)(?!\d)",
        RegexOptions.CultureInvariant
    );

    private static readonly Regex TimeRangeRegex = new(
        @"(?<!\d)(?:[01]?\d|2[0-3]):[0-5]\d|\b(?:с|з|from|от)\s+\d{1,2}(?::\d{2})?\s+(?:до|to|по)\s+\d{1,2}(?::\d{2})?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex DemandRuleRegex = new(
        @"час|годин|hour|сутк|добу|день|дні|days?|month|месяц|місяц|отдых|відпочин|rest|подряд|підряд|consecutive|working\s+days|рабоч\w*\s+дн",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex HeadcountRequirementRegex = new(
        @"(?:нужно|нужны|need|requires?)\s+\d",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex ClauseContinuationRegex = new(
        @"^(?:а|и|and|но|але)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex NumberBeforeWordRegex = new(
        @"\b\d{1,2}\s+[а-яёa-z]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    public static string[] SplitSentences(string instruction)
    {
        return SentenceSplitRegex
            .Split(instruction)
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part.Trim())
            .ToArray();
    }

    public static string[] SplitClauses(string instruction)
    {
        return ClauseSplitRegex
            .Split(instruction)
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part.Trim())
            .ToArray();
    }

    public static bool HasHeadcountNoun(string text) => HeadcountNounRegex.IsMatch(text);

    public static bool HasDayMonthDateExpression(string text) => DayMonthDateRegex.IsMatch(text);

    public static bool HasIncompleteNightWindowMention(string instruction)
    {
        if (!AiTextIntent.HasNightWindowMention(instruction))
        {
            return false;
        }

        var nightSentences = SplitSentences(instruction).Where(AiTextIntent.HasNightWindowMention).ToArray();
        var distinctTimes = nightSentences
            .SelectMany(sentence => ClockTimeRegex.Matches(sentence).Select(match => match.Value))
            .Distinct(StringComparer.Ordinal)
            .Count();
        return distinctTimes < 2;
    }

    public static bool HasSplitDemandPattern(string instruction, bool skipDateSentences, bool skipNumberWordSentences)
    {
        foreach (var sentence in SplitSentences(instruction))
        {
            if (skipDateSentences && DayMonthDateRegex.IsMatch(sentence))
            {
                continue;
            }

            if (skipNumberWordSentences && NumberBeforeWordRegex.IsMatch(sentence))
            {
                continue;
            }

            var clauses = Regex
                .Split(sentence, @"(?:(?<!\d),|,(?!\d))|;")
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part.Trim())
                .ToArray();
            if (clauses.Length < 2)
            {
                continue;
            }

            var hasHeadcountOverall =
                HeadcountNounRegex.IsMatch(sentence) || HeadcountRequirementRegex.IsMatch(sentence);
            if (!hasHeadcountOverall)
            {
                continue;
            }

            var demandLike = 0;
            for (var index = 0; index < clauses.Length; index++)
            {
                var clause = clauses[index];
                if (!TimeRangeRegex.IsMatch(clause) || DemandRuleRegex.IsMatch(clause))
                {
                    continue;
                }

                var hasHeadcountClause =
                    HeadcountNounRegex.IsMatch(clause) || HeadcountRequirementRegex.IsMatch(clause);
                var continuation = index > 0 && ClauseContinuationRegex.IsMatch(clause);
                if (hasHeadcountClause || continuation)
                {
                    demandLike++;
                }
            }

            if (demandLike >= 2)
            {
                return true;
            }
        }

        return false;
    }
}
