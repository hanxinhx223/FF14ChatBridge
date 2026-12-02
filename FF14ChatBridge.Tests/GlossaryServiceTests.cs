using FF14ChatBridge.Data;

namespace FF14ChatBridge.Tests;

public sealed class GlossaryServiceTests
{
    [Fact]
    public void BundledGlossaryLoadsWithTermsAndQuickPhrases()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "FF14ChatBridge", "Data", "glossary.json"));
        var glossary = new GlossaryService(path);
        Assert.True(glossary.Terms.Count >= 60);
        Assert.True(glossary.Phrases.Count >= 100);
        Assert.NotNull(glossary.FindExactChinese("よろしくお願いします"));
    }

    [Fact]
    public void ExactPhraseMatchesAlternateAfterWidthNormalization()
    {
        using var file = new GlossaryFixture();
        var glossary = new GlossaryService(file.Bundled);
        Assert.Equal("好的", glossary.FindExactChinese("  おｋ  "));
        Assert.Null(glossary.FindExactChinese("おｋですか"));
    }

    [Fact]
    public void CustomGlossaryOverridesAndAddsEntries()
    {
        using var file = new GlossaryFixture();
        var glossary = new GlossaryService(file.Bundled, file.Custom);
        Assert.Equal("收到", glossary.FindExactChinese("おｋ"));
        Assert.Equal("感谢", glossary.FindExactChinese("ありがとう"));
    }

    [Fact]
    public void BadCustomGlossaryDoesNotPreventBundledEntries()
    {
        using var file = new GlossaryFixture();
        File.WriteAllText(file.Custom, "{broken");
        var glossary = new GlossaryService(file.Bundled, file.Custom);
        Assert.NotNull(glossary.CustomLoadError);
        Assert.Equal("好的", glossary.FindExactChinese("おｋ"));
    }

    [Fact]
    public void TermScanRespectsAsciiTokenBoundaries()
    {
        using var file = new GlossaryFixture();
        var glossary = new GlossaryService(file.Bundled);
        Assert.Empty(glossary.FindJapaneseTerms("PARTY"));
        Assert.Single(glossary.FindJapaneseTerms("MT お願い"));
    }

    private sealed class GlossaryFixture : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "ff14chatbridge-tests", Guid.NewGuid().ToString("N"));

        public GlossaryFixture()
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Bundled, """
                {"terms":[{"jp":"タンク","cn":"坦克","aliases":["MT"],"category":"职业"}],
                 "phrases":[{"jp":"おｋ","cn":"好的","alts":["おk"],"exactMatch":true,"category":"常用"}]}
                """);
            File.WriteAllText(Custom, """
                {"terms":[],"phrases":[
                  {"jp":"おｋ","cn":"收到","alts":["おk"],"exactMatch":true,"category":"常用"},
                  {"jp":"ありがとう","cn":"感谢","alts":[],"exactMatch":true,"category":"常用"}]}
                """);
        }

        public string Bundled => Path.Combine(directory, "bundled.json");
        public string Custom => Path.Combine(directory, "custom.json");
        public void Dispose() => Directory.Delete(directory, true);
    }
}
