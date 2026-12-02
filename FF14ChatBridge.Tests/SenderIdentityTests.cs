using FF14ChatBridge.Services;

namespace FF14ChatBridge.Tests;

public sealed class SenderIdentityTests
{
    [Fact]
    public void PlayerPayloadIdentifiesOwnCrossWorldMessageEvenWithoutAtSymbol()
    {
        Assert.True(SenderIdentity.IsOwnMessage("AliceExampleWorld", "Alice Example", "Alice Example"));
        Assert.False(SenderIdentity.IsOwnMessage("AliceExampleWorld", "Other Player", "Alice Example"));
    }

    [Fact]
    public void TextFallbackHandlesSimpleAndAtWorldNames()
    {
        Assert.True(SenderIdentity.IsOwnMessage("Alice Example", null, "Alice Example"));
        Assert.True(SenderIdentity.IsOwnMessage("Alice Example@Example", null, "Alice Example"));
        Assert.False(SenderIdentity.IsOwnMessage("Alice ExampleTwo", null, "Alice Example"));
    }
}
