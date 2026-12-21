namespace Rosterithm.AI.Interpretation;

public static class AiOutputGrammar
{
    public const string ScheduleProposal =
        """
            root ::= "{" "\"demand\":" demandOrNull "," "\"positions\":" positionsOrNull "," "\"rules\":" rulesOrNull "," "\"absences\":" absencesOrNull "," "\"preferences\":" preferencesOrNull "," "\"cycles\":" cyclesOrNull "," "\"jointRules\":" jointRulesOrNull "," "\"nightWindow\":" nightWindowOrNull "," "\"clarifications\":" clarifications "," "\"unsupported\":" stringList "}"
            absencesOrNull ::= absences | noValue
            demand ::= "{" "\"workingDays\":" weekdayList "," "\"start\":" time "," "\"end\":" endTime "," "\"minStaff\":" integer "," "\"maxStaff\":" integer "," "\"exceptions\":" exceptions "}"
            exception ::= exceptionOff | exceptionOn
            absences ::= "[" (absence ("," absence)*)? "]"
            absence ::= "{" "\"employee\":" stringOrNull "," "\"status\":" absenceStatusOrNull "," "\"from\":" date "," "\"to\":" date "}"
            absenceStatusOrNull ::= absenceStatus | noValue
            absenceStatus ::= "\"vacation\"" | "\"sick_leave\"" | "\"day_off\""
            """
        + "\n"
        + AiGrammarFragments.Common;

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
