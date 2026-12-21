namespace Rosterithm.AI.Interpretation;

public static class AiCommandGrammar
{
    public const string ScheduleCommand =
        """
            root ::= "{" "\"assignmentEdits\":" editsOrNull "," "\"area\":" areaOrNull "," "\"regenerate\":" boolOrNull "," "\"rules\":" rulesOrNull "," "\"demand\":" demandOrNull "," "\"positions\":" positionsOrNull "," "\"preferences\":" preferencesOrNull "," "\"cycles\":" cyclesOrNull "," "\"jointRules\":" jointRulesOrNull "," "\"nightWindow\":" nightWindowOrNull "," "\"clarifications\":" clarifications "," "\"unsupported\":" stringList "}"
            editsOrNull ::= edits | noValue
            edits ::= "[" (edit ("," edit)*)? "]"
            edit ::= "{" "\"employee\":" stringOrNull "," "\"date\":" date "," "\"toDate\":" dateOrNull "," "\"action\":" actionOrNull "," "\"status\":" editStatusOrNull "," "\"start\":" timeOrNull "," "\"end\":" endTimeOrNull "}"
            actionOrNull ::= editAction | noValue
            editAction ::= "\"set\"" | "\"clear\""
            editStatusOrNull ::= editStatus | noValue
            editStatus ::= "\"work\"" | "\"day_off\"" | "\"vacation\"" | "\"sick_leave\""
            areaOrNull ::= area | noValue
            area ::= "{" "\"employees\":" stringList "," "\"from\":" dateOrNull "," "\"to\":" dateOrNull "}"
            demand ::= demandFull | demandExceptionsOnly | demandPerWeekday
            demandFull ::= "{" "\"workingDays\":" weekdayList "," "\"start\":" time "," "\"end\":" endTime "," "\"minStaff\":" integer "," "\"maxStaff\":" integer "," "\"exceptions\":" exceptions "}"
            demandExceptionsOnly ::= "{" "\"workingDays\":[]" "," "\"start\":null" "," "\"end\":null" "," "\"minStaff\":null" "," "\"maxStaff\":null" "," "\"exceptions\":" exceptions "}"
            demandPerWeekday ::= "{" "\"workingDays\":[]" "," "\"start\":null" "," "\"end\":null" "," "\"minStaff\":null" "," "\"maxStaff\":null" "," "\"exceptions\":" exceptions "," "\"weekdayDemands\":" weekdayDemandList "}"
            weekdayDemandList ::= "[" weekdayDemand ("," weekdayDemand)* "]"
            weekdayDemand ::= "{" "\"day\":" weekday "," "\"start\":" time "," "\"end\":" endTime "," "\"minStaff\":" integer "," "\"maxStaff\":" integer "}"
            exception ::= exceptionOff | exceptionOn | exceptionRemove
            exceptionRemove ::= "{" "\"date\":" date "," "\"working\":null" "," "\"start\":null" "," "\"end\":null" "," "\"minStaff\":null" "," "\"maxStaff\":null" "}"
            """
        + "\n"
        + AiGrammarFragments.Common;
}
