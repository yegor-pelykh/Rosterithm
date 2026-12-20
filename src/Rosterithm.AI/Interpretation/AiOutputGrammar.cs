namespace Rosterithm.AI.Interpretation;

public static class AiOutputGrammar
{
    public const string ScheduleProposal = """
        root ::= "{" ws "\"demand\":" ws demandOrNull ws "," ws "\"positions\":" ws positionsOrNull ws "," ws "\"rules\":" ws rulesOrNull ws "," ws "\"absences\":" ws absencesOrNull ws "," ws "\"preferences\":" ws preferencesOrNull ws "," ws "\"cycles\":" ws cyclesOrNull ws "," ws "\"jointRules\":" ws jointRulesOrNull ws "," ws "\"nightWindow\":" ws nightWindowOrNull ws "," ws "\"clarifications\":" ws clarifications ws "," ws "\"unsupported\":" ws stringList ws "}"
        demandOrNull ::= demand | noValue
        positionsOrNull ::= positions | noValue
        rulesOrNull ::= rules | noValue
        absencesOrNull ::= absences | noValue
        preferencesOrNull ::= preferences | noValue
        cyclesOrNull ::= cycles | noValue
        jointRulesOrNull ::= jointRules | noValue
        nightWindowOrNull ::= nightWindow | noValue
        nightWindow ::= "{" ws "\"start\":" ws stringOrNull ws "," ws "\"end\":" ws stringOrNull ws "}"
        demand ::= "{" ws "\"workingDays\":" ws stringList ws "," ws "\"start\":" ws stringOrNull ws "," ws "\"end\":" ws stringOrNull ws "," ws "\"minStaff\":" ws intOrNull ws "," ws "\"maxStaff\":" ws intOrNull ws "," ws "\"exceptions\":" ws exceptions ws "}"
        exceptions ::= "[" ws (exception (ws "," ws exception)*)? ws "]"
        exception ::= "{" ws "\"date\":" ws stringOrNull ws "," ws "\"working\":" ws boolOrNull ws "," ws "\"start\":" ws stringOrNull ws "," ws "\"end\":" ws stringOrNull ws "," ws "\"minStaff\":" ws intOrNull ws "," ws "\"maxStaff\":" ws intOrNull ws "}"
        positions ::= "[" ws (position (ws "," ws position)*)? ws "]"
        position ::= "{" ws "\"position\":" ws stringOrNull ws "," ws "\"minimum\":" ws intOrNull ws "}"
        rules ::= "{" ws "\"maxConsecutiveDays\":" ws intOrNull ws "," ws "\"maxConsecutivePriority\":" ws priorityOrNull ws "," ws "\"minRest\":" ws restOrNull ws "," ws "\"minHours\":" ws numberOrNull ws "," ws "\"maxHours\":" ws numberOrNull ws "," ws "\"hoursPriority\":" ws priorityOrNull ws "," ws "\"minDailyHours\":" ws numberOrNull ws "," ws "\"maxDailyHours\":" ws numberOrNull ws "," ws "\"dailyHoursPriority\":" ws priorityOrNull ws "," ws "\"minDays\":" ws intOrNull ws "," ws "\"maxDays\":" ws intOrNull ws "," ws "\"daysPriority\":" ws priorityOrNull ws "," ws "\"distributeLoad\":" ws boolOrNull ws "," ws "\"distributeNight\":" ws boolOrNull ws "," ws "\"distributeWeekend\":" ws boolOrNull ws "," ws "\"minimizeHours\":" ws boolOrNull ws "}"
        restOrNull ::= rest | noValue
        rest ::= "{" ws "\"value\":" ws numberOrNull ws "," ws "\"unit\":" ws unitOrNull ws "," ws "\"priority\":" ws priorityOrNull ws "}"
        absences ::= "[" ws (absence (ws "," ws absence)*)? ws "]"
        absence ::= "{" ws "\"employee\":" ws stringOrNull ws "," ws "\"status\":" ws absenceStatusOrNull ws "," ws "\"from\":" ws stringOrNull ws "," ws "\"to\":" ws stringOrNull ws "}"
        preferences ::= "[" ws (preference (ws "," ws preference)*)? ws "]"
        preference ::= "{" ws "\"employee\":" ws stringOrNull ws "," ws "\"type\":" ws preferenceTypeOrNull ws "," ws "\"time\":" ws stringOrNull ws "," ws "\"date\":" ws stringOrNull ws "," ws "\"priority\":" ws priorityOrNull ws "}"
        cycles ::= "[" ws (cycle (ws "," ws cycle)*)? ws "]"
        cycle ::= "{" ws "\"employee\":" ws stringOrNull ws "," ws "\"workDays\":" ws intOrNull ws "," ws "\"offDays\":" ws intOrNull ws "," ws "\"anchorDate\":" ws stringOrNull ws "}"
        jointRules ::= "[" ws (jointRule (ws "," ws jointRule)*)? ws "]"
        jointRule ::= "{" ws "\"firstEmployee\":" ws stringOrNull ws "," ws "\"secondEmployee\":" ws stringOrNull ws "," ws "\"type\":" ws jointTypeOrNull ws "," ws "\"priority\":" ws priorityOrNull ws "}"
        clarifications ::= "[" ws (clarification (ws "," ws clarification)*)? ws "]"
        clarification ::= "{" ws "\"question\":" ws string ws "," ws "\"options\":" ws stringList ws "}"
        stringList ::= "[" ws (string (ws "," ws string)*)? ws "]"
        priorityOrNull ::= priority | noValue
        priority ::= "\"mandatory\"" | "\"high\"" | "\"medium\"" | "\"low\""
        unitOrNull ::= restUnit | noValue
        restUnit ::= "\"hours\"" | "\"days\""
        absenceStatusOrNull ::= absenceStatus | noValue
        absenceStatus ::= "\"vacation\"" | "\"sick_leave\"" | "\"day_off\""
        preferenceTypeOrNull ::= preferenceType | noValue
        preferenceType ::= "\"day_off_on_date\"" | "\"latest_start\"" | "\"avoid_night\""
        jointTypeOrNull ::= jointType | noValue
        jointType ::= "\"together\"" | "\"apart\""
        stringOrNull ::= string | noValue
        intOrNull ::= integer | noValue
        numberOrNull ::= number | noValue
        boolOrNull ::= boolean | noValue
        noValue ::= "null"
        boolean ::= "true" | "false"
        integer ::= "-"? [0-9]+
        number ::= "-"? [0-9]+ ("." [0-9]+)?
        string ::= "\"" ([^"\\\x7F\x00-\x1F] | "\\" (["\\/bfnrt] | "u" [0-9a-fA-F]{4}))* "\""
        ws ::= [ \t\n\r]*
        """;

    public const string FailureAnalysis = """
        root ::= "{" ws "\"summary\":" ws string ws "," ws "\"causes\":" ws causes ws "," ws "\"suggestions\":" ws suggestions ws "}"
        causes ::= "[" ws (cause (ws "," ws cause)*)? ws "]"
        cause ::= "{" ws "\"title\":" ws string ws "," ws "\"explanation\":" ws string ws "," ws "\"evidence\":" ws string ws "}"
        suggestions ::= "[" ws (suggestion (ws "," ws suggestion)*)? ws "]"
        suggestion ::= "{" ws "\"title\":" ws string ws "," ws "\"explanation\":" ws string ws "," ws "\"effect\":" ws string ws "," ws "\"recommended\":" ws boolean ws "}"
        boolean ::= "true" | "false"
        string ::= "\"" ([^"\\\x7F\x00-\x1F] | "\\" (["\\/bfnrt] | "u" [0-9a-fA-F]{4}))* "\""
        ws ::= [ \t\n\r]*
        """;
}
