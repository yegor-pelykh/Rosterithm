namespace Rosterithm.AI.Interpretation;

public static class AiCommandGrammar
{
    public const string ScheduleCommand = """
        root ::= "{" ws "\"assignmentEdits\":" ws editsOrNull ws "," ws "\"area\":" ws areaOrNull ws "," ws "\"regenerate\":" ws boolOrNull ws "," ws "\"rules\":" ws rulesOrNull ws "," ws "\"demand\":" ws demandOrNull ws "," ws "\"positions\":" ws positionsOrNull ws "," ws "\"preferences\":" ws preferencesOrNull ws "," ws "\"cycles\":" ws cyclesOrNull ws "," ws "\"jointRules\":" ws jointRulesOrNull ws "," ws "\"nightWindow\":" ws nightWindowOrNull ws "," ws "\"clarifications\":" ws clarifications ws "," ws "\"unsupported\":" ws stringList ws "}"
        editsOrNull ::= edits | noValue
        edits ::= "[" ws (edit (ws "," ws edit)*)? ws "]"
        edit ::= "{" ws "\"employee\":" ws stringOrNull ws "," ws "\"date\":" ws stringOrNull ws "," ws "\"toDate\":" ws stringOrNull ws "," ws "\"action\":" ws actionOrNull ws "," ws "\"status\":" ws editStatusOrNull ws "," ws "\"start\":" ws stringOrNull ws "," ws "\"end\":" ws stringOrNull ws "}"
        actionOrNull ::= editAction | noValue
        editAction ::= "\"set\"" | "\"clear\""
        editStatusOrNull ::= editStatus | noValue
        editStatus ::= "\"work\"" | "\"day_off\"" | "\"vacation\"" | "\"sick_leave\""
        areaOrNull ::= area | noValue
        area ::= "{" ws "\"employees\":" ws stringList ws "," ws "\"from\":" ws stringOrNull ws "," ws "\"to\":" ws stringOrNull ws "}"
        rulesOrNull ::= rules | noValue
        rules ::= "{" ws "\"maxConsecutiveDays\":" ws intOrNull ws "," ws "\"maxConsecutivePriority\":" ws priorityOrNull ws "," ws "\"minRest\":" ws restOrNull ws "," ws "\"minHours\":" ws numberOrNull ws "," ws "\"maxHours\":" ws numberOrNull ws "," ws "\"hoursPriority\":" ws priorityOrNull ws "," ws "\"minDailyHours\":" ws numberOrNull ws "," ws "\"maxDailyHours\":" ws numberOrNull ws "," ws "\"dailyHoursPriority\":" ws priorityOrNull ws "," ws "\"minDays\":" ws intOrNull ws "," ws "\"maxDays\":" ws intOrNull ws "," ws "\"daysPriority\":" ws priorityOrNull ws "," ws "\"distributeLoad\":" ws boolOrNull ws "," ws "\"distributeNight\":" ws boolOrNull ws "," ws "\"distributeWeekend\":" ws boolOrNull ws "," ws "\"minimizeHours\":" ws boolOrNull ws "}"
        restOrNull ::= rest | noValue
        rest ::= "{" ws "\"value\":" ws numberOrNull ws "," ws "\"unit\":" ws unitOrNull ws "," ws "\"priority\":" ws priorityOrNull ws "}"
        demandOrNull ::= demand | noValue
        demand ::= "{" ws "\"workingDays\":" ws stringList ws "," ws "\"start\":" ws stringOrNull ws "," ws "\"end\":" ws stringOrNull ws "," ws "\"minStaff\":" ws intOrNull ws "," ws "\"maxStaff\":" ws intOrNull ws "," ws "\"exceptions\":" ws exceptions ws "}"
        exceptions ::= "[" ws (exception (ws "," ws exception)*)? ws "]"
        exception ::= "{" ws "\"date\":" ws stringOrNull ws "," ws "\"working\":" ws boolOrNull ws "," ws "\"start\":" ws stringOrNull ws "," ws "\"end\":" ws stringOrNull ws "," ws "\"minStaff\":" ws intOrNull ws "," ws "\"maxStaff\":" ws intOrNull ws "}"
        positionsOrNull ::= positions | noValue
        positions ::= "[" ws (position (ws "," ws position)*)? ws "]"
        position ::= "{" ws "\"position\":" ws stringOrNull ws "," ws "\"minimum\":" ws intOrNull ws "}"
        preferencesOrNull ::= preferences | noValue
        preferences ::= "[" ws (preference (ws "," ws preference)*)? ws "]"
        preference ::= "{" ws "\"employee\":" ws stringOrNull ws "," ws "\"type\":" ws preferenceTypeOrNull ws "," ws "\"time\":" ws stringOrNull ws "," ws "\"date\":" ws stringOrNull ws "," ws "\"priority\":" ws priorityOrNull ws "}"
        cyclesOrNull ::= cycles | noValue
        cycles ::= "[" ws (cycle (ws "," ws cycle)*)? ws "]"
        cycle ::= "{" ws "\"employee\":" ws stringOrNull ws "," ws "\"workDays\":" ws intOrNull ws "," ws "\"offDays\":" ws intOrNull ws "," ws "\"anchorDate\":" ws stringOrNull ws "}"
        jointRulesOrNull ::= jointRules | noValue
        jointRules ::= "[" ws (jointRule (ws "," ws jointRule)*)? ws "]"
        jointRule ::= "{" ws "\"firstEmployee\":" ws stringOrNull ws "," ws "\"secondEmployee\":" ws stringOrNull ws "," ws "\"type\":" ws jointTypeOrNull ws "," ws "\"priority\":" ws priorityOrNull ws "}"
        jointTypeOrNull ::= jointType | noValue
        jointType ::= "\"together\"" | "\"apart\""
        nightWindowOrNull ::= nightWindow | noValue
        nightWindow ::= "{" ws "\"start\":" ws stringOrNull ws "," ws "\"end\":" ws stringOrNull ws "}"
        clarifications ::= "[" ws (clarification (ws "," ws clarification)*)? ws "]"
        clarification ::= "{" ws "\"question\":" ws string ws "," ws "\"options\":" ws stringList ws "}"
        stringList ::= "[" ws (string (ws "," ws string)*)? ws "]"
        priorityOrNull ::= priority | noValue
        priority ::= "\"mandatory\"" | "\"high\"" | "\"medium\"" | "\"low\""
        unitOrNull ::= restUnit | noValue
        restUnit ::= "\"hours\"" | "\"days\""
        preferenceTypeOrNull ::= preferenceType | noValue
        preferenceType ::= "\"day_off_on_date\"" | "\"latest_start\"" | "\"avoid_night\""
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
}
