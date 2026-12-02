using FF14ChatBridge.Services;

namespace FF14ChatBridge.Tests;

public sealed class ChatSendPolicyTests
{
    [Fact]
    public void RemovesNewlinesAndAlwaysPrefixesChannel()
    {
        Assert.True(ChatSendPolicy.TryPrepare(ChatTarget.Party, "こんにちは\n/logout", out var value, out _));
        Assert.Equal("/p こんにちは /logout", value);
    }

    [Fact]
    public void RejectsMoreThan450Utf8BytesIncludingPrefix()
    {
        Assert.False(ChatSendPolicy.TryPrepare(ChatTarget.Say, new string('あ', 150), out _, out _));
    }

    [Fact]
    public void OnlyKnownPrefixCanSelectChannel()
    {
        Assert.True(ChatSendPolicy.TryParsePrefix("/p すみません", ChatTarget.FreeCompany, out var channel, out var body));
        Assert.Equal(ChatTarget.Party, channel);
        Assert.Equal("すみません", body);
        Assert.False(ChatSendPolicy.TryParsePrefix("/logout 今すぐ", ChatTarget.Say, out _, out _));
    }

    [Fact]
    public void NoPrefixUsesConfiguredDefaultButExplicitPrefixOverridesIt()
    {
        Assert.True(ChatSendPolicy.TryParsePrefix("抱歉走慢了", ChatTarget.Party, out var channel, out var body));
        Assert.Equal(ChatTarget.Party, channel);
        Assert.Equal("抱歉走慢了", body);
        Assert.True(ChatSendPolicy.TryParsePrefix("/s 你好", ChatTarget.Party, out channel, out body));
        Assert.Equal(ChatTarget.Say, channel);
        Assert.False(ChatSendPolicy.TryParsePrefix("你好", (ChatTarget)99, out _, out _));
    }

    [Fact]
    public void OwnTranslationIsBlockedFromRecursiveTranslation()
    {
        var guard = new RecursionGuard();
        guard.Mark("[译][A] 你好");
        Assert.True(guard.IsOwnTranslation("[译][A] 你好"));
        Assert.False(guard.IsOwnTranslation("こんにちは"));
    }
}
