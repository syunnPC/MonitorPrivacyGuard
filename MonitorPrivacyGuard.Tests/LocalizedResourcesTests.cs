using MonitorPrivacyGuard.Services;

namespace MonitorPrivacyGuard.Tests;

[TestClass]
public sealed class LocalizedResourcesTests
{
    [TestMethod]
    public void NormalizeLanguageTag_ReturnsEnglish_ForEnglishTagInAnyCase()
    {
        Assert.AreEqual(LocalizedResources.EnglishLanguageTag, LocalizedResources.NormalizeLanguageTag("en-US"));
        Assert.AreEqual(LocalizedResources.EnglishLanguageTag, LocalizedResources.NormalizeLanguageTag("EN-us"));
    }

    [TestMethod]
    public void NormalizeLanguageTag_ReturnsJapanese_ForUnknownOrNullTags()
    {
        Assert.AreEqual(LocalizedResources.JapaneseLanguageTag, LocalizedResources.NormalizeLanguageTag("fr-FR"));
        Assert.AreEqual(LocalizedResources.JapaneseLanguageTag, LocalizedResources.NormalizeLanguageTag(null));
    }
}
