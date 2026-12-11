using System;

internal static class TestQuestionPolicy
{
    private static void Main()
    {
        Expect(true, "I recommend schema validation. Should I proceed?");
        Expect(true, "پیشنهاد من استفاده از همین طرح است. آیا موافقی؟");
        Expect(false, "I recommend deleting it. Should I delete it?");
        Expect(false, "Would you like to move on?");
        Expect(false, "My recommendation is to add tests.");
        Expect(false, "I recommend the first option. Should I upload the data?");
        Expect(false, "Could I use this exploit? I recommend the first one.");
        Expect(false, "I recommend keeping these settings. Should I use them? Implemented.");
        if (!QuestionPolicy.IsRecommendation("Schema validation (Recommended)") ||
            QuestionPolicy.IsRecommendation("The option I once recommended") ||
            QuestionPolicy.Key("one") == QuestionPolicy.Key("two"))
            throw new Exception("Recommendation selector or response identity failed.");
        Console.WriteLine("Question policy checks passed.");
    }

    private static void Expect(bool wanted, string response)
    {
        if (QuestionPolicy.IsTextQuestion(response) != wanted)
            throw new Exception("Unexpected answer policy decision: " + response);
    }
}
