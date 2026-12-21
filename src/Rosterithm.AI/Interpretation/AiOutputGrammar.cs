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
}
