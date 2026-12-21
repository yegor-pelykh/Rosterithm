namespace Rosterithm.AI.Interpretation;

public static class AiDiagnosisGrammar
{
    public const string ScheduleDiagnosis = """
        root ::= "{" "\"causes\":" causes "," "\"suggestions\":" suggestions "}"
        causes ::= "[" (cause ("," cause)*)? "]"
        cause ::= "{" "\"title\":" string "," "\"explanation\":" string "}"
        suggestions ::= "[" (suggestion ("," suggestion)*)? "]"
        suggestion ::= "{" "\"title\":" string "," "\"description\":" string "," "\"changeType\":" changeType "," "\"target\":" stringOrNull "," "\"employee\":" stringOrNull "," "\"secondEmployee\":" stringOrNull "," "\"date\":" dateOrNull "," "\"dateTo\":" dateOrNull "," "\"number\":" numberOrNull "}"
        changeType ::= "\"setRule\"" | "\"removeRule\"" | "\"setDemandMinStaff\"" | "\"setDemandMaxStaff\"" | "\"removePosition\"" | "\"removeCycle\"" | "\"removeJointRule\"" | "\"setAvailability\"" | "\"fullRegeneration\"" | "\"other\""
        date ::= "\"" [0-9][0-9][0-9][0-9] "-" [0-9][0-9] "-" [0-9][0-9] "\""
        dateOrNull ::= date | noValue
        number ::= [0-9]+ ("." [0-9]+)?
        numberOrNull ::= number | noValue
        stringOrNull ::= string | noValue
        noValue ::= "null"
        string ::= "\"" ([^"\\\x7F\x00-\x1F] | "\\" (["\\/bfnrt] | "u" [0-9a-fA-F]{4}))* "\""
        """;
}
