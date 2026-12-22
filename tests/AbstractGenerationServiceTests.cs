using Aiursoft.MoongladeV2.Services;

namespace Aiursoft.MoongladeV2.Tests;

[TestClass]
public class AbstractGenerationServiceTests
{
    [TestMethod]
    public void TrimToSafetyLimit_PreservesNormalSummaryOver500Chars()
    {
        var summary = new string('a', 650) + ".";
        var result = AbstractGenerationService.TrimToSafetyLimit(summary);

        Assert.AreEqual(summary, result);
    }

    [TestMethod]
    public void TrimToSafetyLimit_PrefersSentenceBoundaryWhenExceedingLimit()
    {
        var firstSentence = new string('a', 60) + ".";
        var secondSentence = " " + new string('b', 60) + ".";
        var text = firstSentence + secondSentence;

        var result = AbstractGenerationService.TrimToSafetyLimit(text, maxLength: 100);

        Assert.AreEqual(firstSentence, result);
    }

    [TestMethod]
    public void TrimToSafetyLimit_FallsBackToWordBoundaryWithoutSentenceEnd()
    {
        var text = "word1 word2 word3 word4 word5 word6 word7 word8 word9 word10";

        var result = AbstractGenerationService.TrimToSafetyLimit(text, maxLength: 32);

        Assert.IsTrue(result.EndsWith("..."));
        Assert.AreEqual("word1 word2 word3 word4 word5...", result);
    }
}
