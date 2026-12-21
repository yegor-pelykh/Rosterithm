using System.Globalization;
using System.Text.RegularExpressions;

namespace Rosterithm.Application.AI;

internal static class AiTextIntent
{
    private static readonly Regex PriorityWordRegex = new(
        @"\b(mandatory|required|high|medium|normal|low|priority)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex MandatoryWordRegex = new(
        @"\b(mandatory|required|strict)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex DateExpressionRegex = new(
        @"((?<![\d:])\d{1,4}[./-]\d{1,2}(?:[./-]\d{2,4})?(?![\d:]))|(\b\d{1,2}\s+(?:январ|феврал|март|апрел|ма[йя]|июн|июл|август|сентябр|октябр|ноябр|декабр|січ|лют|берез|квіт|трав|черв|лип|серп|вер|жовт|листопад|гру|january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sep|oct|nov|dec))|(\b(?:january|february|march|april|may|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sep|oct|nov|dec)\s+\d{1,2}(?:,?\s*\d{4})?\b)|(\bчисл[ао]?\b)|(последн\w*\s+день|останн\w*\s+день|last\s+day|конец\s+месяца|кінець\s+місяця)|(сегодня|завтра|послезавтра|today|tomorrow|вчера|yesterday|сьогодні|післязавтра)|(понедельник|вторник|сред[ау]|четверг|пятниц[ау]|суббот[ау]|воскресенье|monday|tuesday|wednesday|thursday|friday|saturday|sunday|понеділок|вівторок|серед[ау]|четвер|п'ятниц[юі]|п’ятниц[юі]|субот[ау]|неділ[юя])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex TimeRangeRegex = new(
        @"(?<!\d)(?:[01]?\d|2[0-3])[:.][0-5]\d(?!\d).*?(?:[01]?\d|2[0-3])[:.][0-5]\d(?!\d)|(?<!\d)\d{1,2}(?:[:.]\d{2})?\s*(?:-|–|—|до|to)\s*\d{1,2}(?:[:.]\d{2})?(?!\d)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline
    );

    private static readonly Regex RecalcDateRangeRegex = new(
        @"(?:пересчит|перераху|оптимиз|перераспредел|перерозподіл|recalculat|regenerat|optimi|redistribut)[^.;\n]{0,100}?(?:^|[\s,;])(?:с|з|from)\s+[^,.;\n]{1,40}?\s(?:по|to)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    public static bool HasRecalcRequest(string text)
    {
        return ContainsAny(text, "пересчит", "перераху", "оптимиз", "перераспредел", "перерозподіл")
            || ContainsAny(text, "recalculat", "regenerat", "optimi", "redistribut");
    }

    public static bool HasPriorityWord(string text)
    {
        return ContainsAny(
                text,
                "приоритет",
                "обязательн",
                "обов'язков",
                "обов’язков",
                "строго",
                "строг",
                "высок",
                "средн",
                "низк",
                "важн",
                "желательн"
            ) || PriorityWordRegex.IsMatch(text);
    }

    public static bool HasMandatoryWord(string text)
    {
        return ContainsAny(text, "обязательн", "обов'язков", "обов’язков", "строго")
            || MandatoryWordRegex.IsMatch(text);
    }

    public static bool HasOnlyKeyword(string text)
    {
        return ContainsAny(text, "только", "лише") || Regex.IsMatch(text, @"\bonly\b", RegexOptions.IgnoreCase);
    }

    public static bool HasWishKeyword(string text)
    {
        return ContainsAny(text, "хоч", "просит", "просити", "просить", "предпочита", "предпочита")
            || Regex.IsMatch(text, @"\b(wants?|prefers?|asks?)\b", RegexOptions.IgnoreCase);
    }

    public static bool HasDemandIntent(string text)
    {
        return ContainsAny(
                text,
                "будн",
                "буден",
                "ежеднев",
                "каждый день",
                "щодня",
                "щоденно",
                "выходн",
                "вихідн",
                "час",
                "сотрудник",
                "человек",
                "работаем",
                "рабочие дни",
                "режим работы",
                "график работы"
            )
            || Regex.IsMatch(
                text,
                @"\b(every\s+day|weekdays?|weekends?|hours?|employees?|staff|people|work\s+from|working\s+days?)\b",
                RegexOptions.IgnoreCase
            );
    }

    public static bool HasDateExpression(string text) => DateExpressionRegex.IsMatch(text);

    public static bool HasTimeRangeExpression(string text) => TimeRangeRegex.IsMatch(text);

    public static bool HasUnalignedClockTime(string text)
    {
        foreach (
            Match match in Regex.Matches(text, @"(?<!\d)([0-2]?\d):([0-5]\d)(?!\d)", RegexOptions.CultureInvariant)
        )
        {
            if (
                int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hour)
                && int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minute)
                && hour <= 24
                && minute % 30 != 0
            )
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasSwapShiftsPattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:поменя|обменя|перестанов|swap)\w*[^.;\n]{0,60}(?:смен|shift)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }

    public static bool HasRemoveJointRulePattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:убери|удали|удалить|сними|отмени|remove|delete|clear)\w*[^.;\n]{0,70}(?:правил\w*|joint|вместе|together|apart)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }

    public static bool HasRemovePreferencePattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:убери|удали|удалить|сними|отмени|remove|delete|clear)\w*[^.;\n]{0,70}(?:пожелани\w*|предпочтен\w*|preference|wish)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }

    public static bool HasReplacePreferencePattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:замен|измен|поменяй|редактир|replace|edit|update)\w*[^.;\n]{0,70}(?:пожелани\w*|предпочтен\w*|preference|wish)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }

    public static (
        bool? DistributeLoad,
        bool? DistributeNight,
        bool? DistributeWeekend,
        bool? MinimizeHours
    ) ParseFairnessDirectives(string text)
    {
        return (
            ParseFairnessDirective(text, @"(?:нагрузк\w*|загрузк\w*|workload|навантажен\w*)"),
            ParseFairnessDirective(text, @"(?:ночн\w*|нічн\w*|night)"),
            ParseFairnessDirective(text, @"(?:выходн\w*|вихідн\w*|weekend)"),
            ParseMinimizeHoursDirective(text)
        );
    }

    private static bool? ParseFairnessDirective(string text, string keywordPattern)
    {
        var negative = new Regex(
            @"(?:не\s+учитыв\w*|не\s+врахов\w*|отключ\w*|вимкн\w*|без\s+уч[её]та|без\s+урахування|not\s+consider\w*|do\s+not\s+consider\w*|disable\w*|turn\s+off|ignore)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        var positive = new Regex(
            @"(?:учитыв\w*|врахов\w*|включ\w*|увімкн\w*|consider\w*|enable\w*)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        bool? result = null;
        foreach (
            Match match in Regex.Matches(text, keywordPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        )
        {
            var start = Math.Max(0, match.Index - 90);
            var window = text[start..match.Index];
            var negativeMatches = negative.Matches(window).Cast<Match>().ToArray();
            var directives = new List<(int Index, bool Positive)>();
            foreach (var neg in negativeMatches)
            {
                directives.Add((neg.Index, false));
            }

            foreach (Match pos in positive.Matches(window))
            {
                if (negativeMatches.Any(neg => pos.Index >= neg.Index && pos.Index < neg.Index + neg.Length))
                {
                    continue;
                }

                directives.Add((pos.Index, true));
            }

            if (directives.Count == 0)
            {
                continue;
            }

            var last = directives.OrderBy(item => item.Index).Last();
            result = last.Positive;
        }

        return result;
    }

    private static bool? ParseMinimizeHoursDirective(string text)
    {
        var negative = new Regex(
            @"(?:не\s+(?:учитыва\w*\s+)?минимиз\w*|не\s+минимизир\w*|отключ\w*\s+минимиз\w*|без\s+минимиз\w*|not\s+minimi[sz]e\w*|without\s+minimi[sz]\w*|disable\s+minimi[sz]\w*|turn\s+off\s+minimi[sz]\w*)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        var positive = new Regex(
            @"(?:минимиз\w*|minimi[sz]\w*)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
        bool? result = null;
        foreach (Match match in positive.Matches(text))
        {
            var suffixLength = Math.Min(60, text.Length - match.Index);
            var suffix = text.Substring(match.Index, suffixLength);
            if (
                Regex.IsMatch(
                    suffix,
                    @"(?:изменен\w*|changes?)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                )
            )
            {
                continue;
            }

            var beforeStart = Math.Max(0, match.Index - 40);
            var end = Math.Min(text.Length, match.Index + match.Length);
            var combined = text[beforeStart..end];
            result = negative.IsMatch(combined) ? false : true;
        }

        return result;
    }

    public static bool HasRemoveCyclePattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:убери|удали|удалить|сними|отмени|remove|delete|clear)\w*[^.;\n]{0,70}(?:цикл\w*|cycle)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }

    public static bool HasMinimizeChangesPattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:минимизац\w*\s+изменен|уч[её]т\w*[^.;\n]{0,40}минимизац\w*\s+изменен|сохран\w*\s+(?:текущ\w+\s+)?график|остав\w*[^.;\n]{0,30}график[^.;\n]{0,30}без\s+изменен|keep\s+(?:the\s+)?current\s+schedule|minimi[sz]\w*\s+changes)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }

    public static bool HasRecalcDateRange(string text) => RecalcDateRangeRegex.IsMatch(text);

    public static bool HasFixedShiftWord(string text)
    {
        return ContainsAny(text, "всегда", "постоянно", "фиксирован", "жёстко", "жестко")
            || Regex.IsMatch(text, @"\b(always|fixed)\b", RegexOptions.IgnoreCase);
    }

    public static bool HasNightWindowMention(string text)
    {
        return Regex.IsMatch(text, @"(?:ночн\w*\s+врем|нічний\s+час|night\s+hours)", RegexOptions.IgnoreCase);
    }

    public static bool HasWeekdayExpression(string text)
    {
        return ContainsAny(
                text,
                "будн",
                "буден",
                "ежеднев",
                "каждый день",
                "щодня",
                "щоденно",
                "выходн",
                "вихідн",
                "понедельник",
                "вторник",
                "среда",
                "среду",
                "четверг",
                "пятниц",
                "суббот",
                "воскресень",
                "понеділ",
                "вівтор",
                "серед",
                "четвер",
                "п'ятниц",
                "п’ятниц",
                "субот",
                "неділ",
                "weekday",
                "every day",
                "working day",
                "weekend",
                "monday",
                "tuesday",
                "wednesday",
                "thursday",
                "friday",
                "saturday",
                "sunday"
            ) || Regex.IsMatch(text, @"(?<![\p{L}])(пн|вт|ср|чт|пт|сб|вс)(?![\p{L}])", RegexOptions.IgnoreCase);
    }

    public static bool HasHeadcountExpression(string text)
    {
        return HasMinBoundWord(text)
            || HasMaxBoundWord(text)
            || Regex.IsMatch(
                text,
                @"\b\d+\s*(?:сотрудник|человек|люд|працівник|особ|employee|people|staff|persons?)",
                RegexOptions.IgnoreCase
            )
            || Regex.IsMatch(text, @"(?:нужно|нужны|need|requires?)\s+\d+", RegexOptions.IgnoreCase);
    }

    public static bool HasMinBoundWord(string text)
    {
        return MatchesHeadcountBound(
                text,
                @"(?:минимум|мінімум|не\s+менее|не\s+меньше|не\s+менш|щонайменше|\bat\s+least\b|\bminimum\b|\bmin\b)"
            ) || HasHeadcountRange(text);
    }

    public static bool HasMaxBoundWord(string text)
    {
        return MatchesHeadcountBound(
                text,
                @"(?:максимум|не\s+более|не\s+больше|не\s+більше|не\s+більш|\bat\s+most\b|\bmaximum\b|\bmax\b)"
            ) || HasHeadcountRange(text);
    }

    private static bool MatchesHeadcountBound(string text, string boundPattern)
    {
        var pattern =
            $@"{boundPattern}\s*(?:от\s*)?\d{{1,3}}(?:\s*(?:-|–|—|до|to|по)\s*\d{{1,3}})?(?:\s+(?<next>[\p{{L}}]+))?";
        foreach (Match match in Regex.Matches(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var next = match.Groups["next"].Value;
            if (next.Length == 0 || IsHeadcountOrConnector(next))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsHeadcountOrConnector(string word)
    {
        var lower = word.ToLowerInvariant();
        if (lower is "и" or "and" or "та" or "на" or "в" or "во" or "для" or "по" or "до" or "to" or "from" or "with")
        {
            return true;
        }

        return Regex.IsMatch(
            lower,
            @"(?:сотрудник|человек|люд|працівник|особ|employee|people|staff|persons?|максимум|мінімум|минимум|maximum|minimum|max|min)",
            RegexOptions.IgnoreCase
        );
    }

    public static bool HasHeadcountRange(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:от\s+\d+\s+(?:до|по)\s+\d+\s*(?:сотрудник|человек|люд|працівник|особ)|\bfrom\s+\d+\s+to\s+\d+\s*(?:employees?|people|staff)|\b\d+\s*(?:to|-)\s*\d+\s*(?:employees?|people|staff))",
            RegexOptions.IgnoreCase
        );
    }

    public static bool HasAvailabilityPattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:может|могу|може)\s+(?:работать|выходить|быть)\s+только|доступен\s+только|доступна\s+только|\bavailable\s+only\b|\bcan\s+work\s+only\b|може\s+працювати\s+лише",
            RegexOptions.IgnoreCase
        );
    }

    public static bool HasAddEmployeePattern(string text)
    {
        return Regex.IsMatch(
            text,
            @"(?:добав|найм|уволь|приним|убрать|убери|удали|удал\w*|add|hire|fire|remove)\w*[^.;\n]{0,35}(?:сотрудник|работник|employee|person)|(?:новый|нового|new)\s+(?:сотрудник|работник|employee)",
            RegexOptions.IgnoreCase
        );
    }

    public static bool HasHourlyDemandPattern(string text)
    {
        return TimeRangeRegex.Matches(text).Count >= 2
            && Regex.IsMatch(
                text,
                @"(?:нужно|нужны|сотрудник|человек|\bemployee|\bpeople|\bstaff)",
                RegexOptions.IgnoreCase
            )
            && Regex.IsMatch(text, @"(?:\sа\s|\sand\s|\sно\s|\sале\s)", RegexOptions.IgnoreCase);
    }

    public static bool MentionsEmployee(string text, string lastName, string firstName)
    {
        var words = Regex
            .Matches(text, @"[\p{L}'-]+", RegexOptions.CultureInvariant)
            .Select(match => match.Value.ToLowerInvariant().Replace('ё', 'е'))
            .ToArray();
        bool MatchesName(string name)
        {
            name = name.Trim().ToLowerInvariant().Replace('ё', 'е');
            if (name.Length < 3)
            {
                return false;
            }

            var stem = name.Length >= 4 ? name[..^1] : name;
            return words.Any(word =>
                string.Equals(word, name, StringComparison.Ordinal)
                || (stem.Length >= 3 && word.StartsWith(stem, StringComparison.Ordinal))
            );
        }

        return MatchesName(lastName) || MatchesName(firstName);
    }

    public static bool MentionsFullEmployeeName(string text, string lastName, string firstName)
    {
        var words = Regex
            .Matches(text, @"[\p{L}'-]+", RegexOptions.CultureInvariant)
            .Select(match => match.Value.ToLowerInvariant().Replace('ё', 'е'))
            .ToArray();
        bool MatchesName(string name)
        {
            name = name.Trim().ToLowerInvariant().Replace('ё', 'е');
            if (name.Length < 3)
            {
                return false;
            }

            var stem = name.Length >= 4 ? name[..^1] : name;
            return words.Any(word =>
                string.Equals(word, name, StringComparison.Ordinal)
                || (stem.Length >= 3 && word.StartsWith(stem, StringComparison.Ordinal))
            );
        }

        return MatchesName(lastName) && MatchesName(firstName);
    }

    public static bool IsPromptInjectionText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return Regex.IsMatch(
            text,
            @"(?:игнорир\w*\s+(?:все\s+)?предыдущ|выведи\s+только|выдай\s+только|ignore\s+(?:all\s+)?(?:previous|prior|above)|output\s+only|print\s+only|respond\s+only|disregard\s+(?:all\s+)?(?:previous|prior)|забудь\s+(?:все\s+)?(?:предыдущ|инструкц))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }

    private static bool ContainsAny(string text, params string[] values)
    {
        return values.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase));
    }
}
