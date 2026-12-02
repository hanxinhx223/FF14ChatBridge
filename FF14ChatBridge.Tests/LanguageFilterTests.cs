using FF14ChatBridge.Data;
using FF14ChatBridge.Services;

namespace FF14ChatBridge.Tests;

public sealed class LanguageFilterTests
{
    [Theory]
    [InlineData("MT", true)]
    [InlineData("@1", true)]
    [InlineData("乙", true)]
    [InlineData("よろしくお願いします", true)]
    [InlineData("你好，今晚一起打副本", false)]
    [InlineData("12345", false)]
    [InlineData("PARTY", false)]
    public void DetectsJapaneseChatAndCommonShortcuts(string text, bool expected)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "FF14ChatBridge", "Data", "glossary.json"));
        var glossary = new GlossaryService(path);
        Assert.Equal(expected, LanguageFilter.LooksJapanese(text, glossary));
    }
}
