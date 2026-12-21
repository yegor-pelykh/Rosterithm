namespace Rosterithm.AI.Interpretation;

internal static class AiGrammarFragments
{
    internal const string Common = """
        demandOrNull ::= demand | noValue
        positionsOrNull ::= positions | noValue
        rulesOrNull ::= rules | noValue
        preferencesOrNull ::= preferences | noValue
        cyclesOrNull ::= cycles | noValue
        jointRulesOrNull ::= jointRules | noValue
        nightWindowOrNull ::= nightWindow | noValue
        nightWindow ::= "{" "\"start\":" time "," "\"end\":" time "}"
        exceptions ::= "[" (exception ("," exception)*)? "]"
        exceptionOff ::= "{" "\"date\":" date "," "\"working\":false" "," "\"start\":null" "," "\"end\":null" "," "\"minStaff\":null" "," "\"maxStaff\":null" "}"
        exceptionOn ::= "{" "\"date\":" date "," "\"working\":true" "," "\"start\":" time "," "\"end\":" endTime "," "\"minStaff\":" integer "," "\"maxStaff\":" integer "}"
        positions ::= "[" (position ("," position)*)? "]"
        position ::= "{" "\"position\":" string "," "\"minimum\":" integer "}"
        rules ::= "{" "\"maxConsecutiveDays\":" intOrNull "," "\"maxConsecutivePriority\":" priorityOrNull "," "\"minRest\":" restOrNull "," "\"minHours\":" numberOrNull "," "\"maxHours\":" numberOrNull "," "\"hoursPriority\":" priorityOrNull "," "\"minDailyHours\":" numberOrNull "," "\"maxDailyHours\":" numberOrNull "," "\"dailyHoursPriority\":" priorityOrNull "," "\"minDays\":" intOrNull "," "\"maxDays\":" intOrNull "," "\"daysPriority\":" priorityOrNull "," "\"distributeLoad\":" boolOrNull "," "\"distributeNight\":" boolOrNull "," "\"distributeWeekend\":" boolOrNull "," "\"minimizeHours\":" boolOrNull "}"
        restOrNull ::= rest | noValue
        rest ::= "{" "\"value\":" number "," "\"unit\":" restUnit "," "\"priority\":" priorityOrNull "}"
        preferences ::= "[" (preference ("," preference)*)? "]"
        preference ::= "{" "\"employee\":" stringOrNull "," "\"type\":" preferenceTypeOrNull "," "\"time\":" timeOrNull "," "\"date\":" dateOrNull "," "\"priority\":" priorityOrNull "}"
        cycles ::= "[" (cycle ("," cycle)*)? "]"
        cycle ::= "{" "\"employee\":" stringOrNull "," "\"workDays\":" integer "," "\"offDays\":" integer "," "\"anchorDate\":" dateOrNull "}"
        jointRules ::= "[" (jointRule ("," jointRule)*)? "]"
        jointRule ::= "{" "\"firstEmployee\":" stringOrNull "," "\"secondEmployee\":" stringOrNull "," "\"type\":" jointTypeOrNull "," "\"priority\":" priorityOrNull "}"
        clarifications ::= "[" (clarification ("," clarification ("," clarification ("," clarification)?)?)?)? "]"
        clarification ::= "{" "\"question\":" string "," "\"options\":" clarificationOptions "}"
        clarificationOptions ::= "[" (string ("," string ("," string ("," string)?)?)?)? "]"
        stringList ::= "[" (string ("," string)*)? "]"
        priorityOrNull ::= priority | noValue
        priority ::= "\"mandatory\"" | "\"high\"" | "\"medium\"" | "\"low\""
        restUnit ::= "\"hours\"" | "\"days\""
        preferenceTypeOrNull ::= preferenceType | noValue
        preferenceType ::= "\"day_off_on_date\"" | "\"latest_start\"" | "\"avoid_night\""
        jointTypeOrNull ::= jointType | noValue
        jointType ::= "\"together\"" | "\"apart\""
        weekday ::= "\"mon\"" | "\"tue\"" | "\"wed\"" | "\"thu\"" | "\"fri\"" | "\"sat\"" | "\"sun\""
        weekdayList ::= "[" (weekday ("," weekday)*)? "]"
        date ::= "\"" [0-9][0-9][0-9][0-9] "-" [0-9][0-9] "-" [0-9][0-9] "\""
        dateOrNull ::= date | noValue
        time ::= "\"" ("0"? [0-9] | "1" [0-9] | "2" [0-3]) ":" ("00" | "30") "\""
        timeOrNull ::= time | noValue
        endTime ::= time | "\"24:00\""
        endTimeOrNull ::= endTime | noValue
        stringOrNull ::= string | noValue
        intOrNull ::= integer | noValue
        numberOrNull ::= number | noValue
        boolOrNull ::= boolean | noValue
        noValue ::= "null"
        boolean ::= "true" | "false"
        integer ::= [0-9]+
        number ::= [0-9]+ ("." [0-9]+)?
        string ::= "\"" ([^"\\\x7F\x00-\x1F] | "\\" (["\\/bfnrt] | "u" [0-9a-fA-F]{4}))* "\""
        """;
}
