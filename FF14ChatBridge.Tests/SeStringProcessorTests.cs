using FF14ChatBridge.Services;

namespace FF14ChatBridge.Tests;

public sealed class SeStringProcessorTests
{
    [Fact]
    public void RestoresPayloadInTranslatedPosition()
    {
        var snapshot = SeStringProcessor.Extract([
            SeStringPart<string>.FromText("これ "),
            SeStringPart<string>.FromPayload("ITEM-LINK"),
            SeStringPart<string>.FromText(" ください"),
        ]);
        Assert.Equal("これ {PL_0} ください", snapshot.Template);
        Assert.True(SeStringProcessor.TryRestore(snapshot, "请给我{PL_0}，谢谢", out var output));
        Assert.Equal(3, output.Count);
        Assert.Equal("ITEM-LINK", output[1].Payload);
    }

    [Theory]
    [InlineData("链接丢失")]
    [InlineData("{PL_0} 和 {PL_0}")]
    [InlineData("{PL_1}")]
    public void RejectsMissingRepeatedOrInventedPayloads(string translated)
    {
        var snapshot = SeStringProcessor.Extract([SeStringPart<string>.FromPayload("LINK")]);
        Assert.False(SeStringProcessor.TryRestore(snapshot, translated, out _));
    }

    [Fact]
    public void RefusesReservedPlaceholderInPlayerText()
    {
        Assert.Throws<ArgumentException>(() => SeStringProcessor.Extract([
            SeStringPart<string>.FromText("{PL_0}"),
        ]));
    }

    [Theory]
    [InlineData("在这里集合")]
    [InlineData("在这里集合 {PL_9}")]
    [InlineData("在这里集合 {PL_0")]
    [InlineData("在这里集合 {PL broken}")]
    public void BrokenPlaceholderKeepsTranslationAndAppendsOriginalLink(string translated)
    {
        var snapshot = SeStringProcessor.Extract([
            SeStringPart<string>.FromText("集合 "),
            SeStringPart<string>.FromPayload("MAP-LINK"),
        ]);
        var output = SeStringProcessor.RestoreWithFallback(snapshot, translated, out var fallback);
        Assert.True(fallback);
        Assert.Equal("在这里集合", output[0].Text);
        Assert.Equal("MAP-LINK", output[^1].Payload);
        Assert.DoesNotContain("PL", string.Concat(output.Select(part => part.Text)));
    }

    [Fact]
    public void ValidPlaceholderStaysAtTranslatedPosition()
    {
        var snapshot = SeStringProcessor.Extract([
            SeStringPart<string>.FromText("集合 "),
            SeStringPart<string>.FromPayload("MAP-LINK"),
        ]);
        var output = SeStringProcessor.RestoreWithFallback(snapshot, "这里{PL_0}集合", out var fallback);
        Assert.False(fallback);
        Assert.Equal("MAP-LINK", output[1].Payload);
    }

    [Fact]
    public void FallbackKeepsTextBetweenOriginalLinkPayloads()
    {
        var snapshot = SeStringProcessor.Extract([
            SeStringPart<string>.FromText("请看 "),
            SeStringPart<string>.FromPayload("ITEM-START"),
            SeStringPart<string>.FromText("装备名称"),
            SeStringPart<string>.FromPayload("ITEM-END"),
        ]);
        var output = SeStringProcessor.RestoreWithFallback(snapshot, "请看这里", out var fallback);
        Assert.True(fallback);
        Assert.Contains(output, part => part.Text == "装备名称");
        Assert.Equal("ITEM-START", output[^3].Payload);
        Assert.Equal("ITEM-END", output[^1].Payload);
    }
}
