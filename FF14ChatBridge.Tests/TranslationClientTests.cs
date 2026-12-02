using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FF14ChatBridge.Services;

namespace FF14ChatBridge.Tests;

public sealed class TranslationClientTests
{
    [Fact]
    public async Task ConcurrentIdenticalRequestsShareOneCallAndThenHitCache()
    {
        var handler = new FakeHandler(async request =>
        {
            await Task.Delay(30);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-key", request.Headers.Authorization?.Parameter);
            return Json("你好");
        });
        using var http = new HttpClient(handler);
        using var client = new TranslationClient(http, () => new ProviderSettings("https://api.example.test/v1", "test", "test-key"));
        var request = new TranslationRequest(TranslationDirection.JapaneseToChinese, "こんにちは", ["挨拶 → 问候"], 1);
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.TranslateAsync(request)));
        Assert.All(results, result => Assert.Equal("你好", result.Text));
        Assert.Equal(1, handler.Calls);
        Assert.True((await client.TranslateAsync(request)).FromCache);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ParsesReverseTranslationJsonAndFallsBackToPlainText()
    {
        var handler = new FakeHandler(_ => Task.FromResult(Json("{\"jp\":\"よろしくお願いします\",\"back_cn\":\"请多关照\"}")));
        using var client = new TranslationClient(new HttpClient(handler), () => new ProviderSettings("https://api.example.test/v1", "test", ""), ownsHttp: true);
        var result = await client.TranslateAsync(new TranslationRequest(TranslationDirection.ChineseToJapanese, "请多关照", []));
        Assert.Equal("よろしくお願いします", result.Text);
        Assert.Equal("请多关照", result.BackChinese);
    }

    [Fact]
    public void KeepsOnlySixRecentMessagesPerChannel()
    {
        using var client = new TranslationClient(new HttpClient(), () => new ProviderSettings("https://api.example.test/v1", "test", ""), ownsHttp: true);
        for (var i = 0; i < 9; i++) client.RecordContext(1, i.ToString());
        Assert.Equal(["3", "4", "5", "6", "7", "8"], client.GetRecentContext(1));
        Assert.Empty(client.GetRecentContext(2));
    }

    [Fact]
    public async Task RejectsInsecureRemoteHttpEndpoint()
    {
        using var client = new TranslationClient(new HttpClient(),
            () => new ProviderSettings("http://api.example.test/v1", "test", ""), ownsHttp: true);
        await Assert.ThrowsAsync<ArgumentException>(() => client.TranslateAsync(
            new TranslationRequest(TranslationDirection.JapaneseToChinese, "こんにちは", [])));
    }

    [Fact]
    public async Task IncomingRequestUsesPriorContextSnapshotWithoutItsOwnMessage()
    {
        string? sentBody = null;
        var handler = new FakeHandler(async request =>
        {
            sentBody = await request.Content!.ReadAsStringAsync();
            return Json("中文译文");
        });
        using var client = new TranslationClient(new HttpClient(handler),
            () => new ProviderSettings("https://api.example.test/v1", "test", ""), ownsHttp: true);
        client.RecordContext(10, "前一条日文");
        var priorContext = client.GetRecentContext(10);
        client.RecordContext(10, "今回のメッセージ");
        await client.TranslateAsync(new TranslationRequest(
            TranslationDirection.JapaneseToChinese, "今回のメッセージ", [], 10, priorContext));

        using var json = JsonDocument.Parse(sentBody!);
        var messages = json.RootElement.GetProperty("messages");
        var context = messages[1].GetProperty("content").GetString()!;
        Assert.Contains("前一条日文", context);
        Assert.DoesNotContain("今回のメッセージ", context);
        var lastMessage = messages[messages.GetArrayLength() - 1].GetProperty("content").GetString();
        Assert.Equal("<text>今回のメッセージ</text>", lastMessage);
    }

    [Fact]
    public async Task RetriesOnceWhenJapaneseToChineseReturnsKanaReply()
    {
        var calls = 0;
        var handler = new FakeHandler(_ =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? Json("了解です！お待ちしております。")
                : Json("不好意思，请稍等一下"));
        });
        using var client = new TranslationClient(new HttpClient(handler),
            () => new ProviderSettings("https://api.example.test/v1", "test", ""), ownsHttp: true);

        var result = await client.TranslateAsync(new TranslationRequest(
            TranslationDirection.JapaneseToChinese, "すみません 少々お待ちを", []));

        Assert.Equal(2, calls);
        Assert.Equal("不好意思，请稍等一下", result.Text);
    }

    [Theory]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash", true)]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-pro", false)]
    [InlineData("https://api.openai.com/v1", "gpt-4o-mini", false)]
    [InlineData("https://generativelanguage.googleapis.com.evil.test/v1", "gemini-2.5-flash", false)]
    public async Task RequestBudgetAndReasoningEffortFollowProviderModel(string baseUrl, string model, bool expectNone)
    {
        string? sentBody = null;
        var handler = new FakeHandler(async request =>
        {
            sentBody = await request.Content!.ReadAsStringAsync();
            return Json("中文译文");
        });
        using var client = new TranslationClient(new HttpClient(handler),
            () => new ProviderSettings(baseUrl, model, ""), ownsHttp: true);
        await client.TranslateAsync(new TranslationRequest(TranslationDirection.JapaneseToChinese, "よろしく", []));

        using var json = JsonDocument.Parse(sentBody!);
        Assert.Equal(512, json.RootElement.GetProperty("max_tokens").GetInt32());
        var hasReasoning = json.RootElement.TryGetProperty("reasoning_effort", out var effort);
        Assert.Equal(expectNone, hasReasoning);
        if (expectNone) Assert.Equal("none", effort.GetString());
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent("{\"choices\":[{\"message\":{\"content\":" +
            System.Text.Json.JsonSerializer.Serialize(content) + "}}]}", Encoding.UTF8, "application/json"),
    };

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> response) : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return await response(request);
        }
    }
}
