using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FF14ChatBridge.Services;

public enum TranslationDirection { JapaneseToChinese, ChineseToJapanese, EnglishToChinese, ChineseToEnglish }

public sealed record ProviderSettings(string BaseUrl, string Model, string ApiKey, int TimeoutSeconds = 8);

public sealed record TranslationRequest(
    TranslationDirection Direction,
    string Source,
    IReadOnlyList<string> Terminology,
    int Channel = 0,
    IReadOnlyList<string>? ContextSnapshot = null,
    bool TraditionalChinese = false);

public sealed record TranslationResult(string Text, string? BackChinese = null, bool FromCache = false);

public sealed class TranslationClient : IDisposable
{
    private const int ContextLimit = 6;
    private static readonly TimeSpan ContextLifetime = TimeSpan.FromMinutes(5);

    private readonly HttpClient http;
    private readonly Func<ProviderSettings> settings;
    private readonly bool ownsHttp;
    private readonly int cacheCapacity;
    private readonly object cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, TranslationResult Value)>> cache = [];
    private readonly LinkedList<(string Key, TranslationResult Value)> lru = [];
    private readonly ConcurrentDictionary<string, Lazy<Task<TranslationResult>>> inFlight = new();
    private readonly ConcurrentDictionary<int, ContextBucket> contexts = new();
    private readonly CancellationTokenSource shutdown = new();
    private bool disposed;

    public TranslationClient(HttpClient http, Func<ProviderSettings> settings, int cacheCapacity = 500, bool ownsHttp = false)
    {
        this.http = http;
        this.settings = settings;
        this.ownsHttp = ownsHttp;
        this.cacheCapacity = Math.Max(1, cacheCapacity);
    }

    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (string.IsNullOrWhiteSpace(request.Source)) throw new ArgumentException("Source is empty.", nameof(request));
        var provider = settings();
        ValidateProvider(provider);
        var key = MakeKey(request, provider);
        if (TryGetCached(key, out var cached)) return cached with { FromCache = true };

        var pending = inFlight.GetOrAdd(key, _ => new Lazy<Task<TranslationResult>>(
            () => ExecuteAndRemoveAsync(key, request, provider), LazyThreadSafetyMode.ExecutionAndPublication));
        return await pending.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var provider = settings();
        ValidateProvider(provider);
        _ = await SendAsync(new TranslationRequest(TranslationDirection.JapaneseToChinese, "テスト", []),
            provider, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var provider = settings();
        ValidateProvider(provider, requireModel: false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(provider.TimeoutSeconds, 1, 60)));

        using var message = new HttpRequestMessage(HttpMethod.Get, provider.BaseUrl.TrimEnd('/') + "/models");
        if (!string.IsNullOrWhiteSpace(provider.ApiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);

        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        var responseText = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(FormatHttpError((int)response.StatusCode, responseText), null, response.StatusCode);

        return ParseModelIds(responseText);
    }

    public void RecordContext(int channel, string original)
    {
        if (string.IsNullOrWhiteSpace(original) || disposed) return;
        var bucket = contexts.GetOrAdd(channel, _ => new ContextBucket());
        lock (bucket.Sync)
        {
            var now = DateTimeOffset.UtcNow;
            TrimContext(bucket, now);
            bucket.Messages.Enqueue((now, original));
            while (bucket.Messages.Count > ContextLimit) bucket.Messages.Dequeue();
        }
    }

    public IReadOnlyList<string> GetRecentContext(int channel)
    {
        if (!contexts.TryGetValue(channel, out var bucket)) return [];
        lock (bucket.Sync)
        {
            TrimContext(bucket, DateTimeOffset.UtcNow);
            return bucket.Messages.Select(x => x.Text).ToArray();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        shutdown.Cancel();
        shutdown.Dispose();
        if (ownsHttp) http.Dispose();
    }

    private async Task<TranslationResult> ExecuteAndRemoveAsync(string key, TranslationRequest request, ProviderSettings provider)
    {
        try
        {
            var result = await SendAsync(request, provider, shutdown.Token).ConfigureAwait(false);
            PutCached(key, result);
            return result;
        }
        finally
        {
            inFlight.TryRemove(key, out _);
        }
    }

    private async Task<TranslationResult> SendAsync(TranslationRequest request, ProviderSettings provider,
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(provider.TimeoutSeconds, 1, 60)));
        var prompt = BuildSystemPrompt(request);
        var context = request.ContextSnapshot ?? GetRecentContext(request.Channel);
        var messages = BuildMessages(request, prompt, context, strictRetry: false);

        var content = await RequestCompletionAsync(provider, messages, timeout.Token).ConfigureAwait(false);
        if (request.Direction is TranslationDirection.JapaneseToChinese or TranslationDirection.EnglishToChinese)
        {
            var cleaned = CleanTranslatedText(content);
            // 防跑偏兜底：若日译中时小模型用日语回复，强制纠偏重试一次
            if (request.Direction == TranslationDirection.JapaneseToChinese && ContainsKana(cleaned))
            {
                var retryMessages = BuildMessages(request, prompt, context, strictRetry: true);
                var retried = await RequestCompletionAsync(provider, retryMessages, timeout.Token).ConfigureAwait(false);
                var retriedClean = CleanTranslatedText(retried);
                if (!string.IsNullOrWhiteSpace(retriedClean)) cleaned = retriedClean;
            }
            return new TranslationResult(cleaned);
        }

        var clean = content.Trim();
        if (clean.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLine = clean.IndexOf('\n');
            var lastFence = clean.LastIndexOf("```", StringComparison.Ordinal);
            if (firstLine >= 0 && lastFence > firstLine) clean = clean[(firstLine + 1)..lastFence].Trim();
        }
        try
        {
            using var json = JsonDocument.Parse(clean);
            var targetProp = request.Direction == TranslationDirection.ChineseToEnglish ? "en" : "jp";
            if ((json.RootElement.TryGetProperty(targetProp, out var outText) || json.RootElement.TryGetProperty("jp", out outText)) &&
                outText.ValueKind == JsonValueKind.String)
            {
                var back = json.RootElement.TryGetProperty("back_cn", out var cn) && cn.ValueKind == JsonValueKind.String
                    ? cn.GetString() : null;
                return new TranslationResult(outText.GetString()?.Trim() ?? string.Empty, back?.Trim());
            }
        }
        catch (JsonException) { /* A compatible endpoint may ignore the JSON instruction. */ }
        return new TranslationResult(content.Trim());
    }

    private static List<object> BuildMessages(TranslationRequest request, string prompt,
        IReadOnlyList<string> context, bool strictRetry)
    {
        var messages = new List<object> { new { role = "system", content = prompt } };
        if (context.Count > 0)
            messages.Add(new { role = "system", content = "同频道前文参考（切勿翻译或回复这些内容）：\n" + string.Join("\n", context) });

        var cnLabel = request.TraditionalChinese ? "繁體中文" : "简体中文";
        if (request.Direction == TranslationDirection.JapaneseToChinese)
        {
            messages.Add(new { role = "user", content = "<text>すみません 少々お待ちを</text>" });
            messages.Add(new { role = "assistant", content = request.TraditionalChinese ? "不好意思，請稍等一下" : "不好意思，请稍等一下" });
            messages.Add(new { role = "user", content = "<text>RC入れますね、フリロでいいですか？</text>" });
            messages.Add(new { role = "assistant", content = request.TraditionalChinese ? "我發準備確認了，裝備隨便Roll可以嗎？" : "我发准备确认了，装备随便Roll可以吗？" });
            var userPrompt = strictRetry
                ? $"严禁回复对方、严禁输出任何日文假名或解释，必须直接把下面内容译为{cnLabel}：\n<text>{request.Source}</text>"
                : $"<text>{request.Source}</text>";
            messages.Add(new { role = "user", content = userPrompt });
        }
        else if (request.Direction == TranslationDirection.EnglishToChinese)
        {
            messages.Add(new { role = "user", content = "<text>mb walked into aoe, ready when u are</text>" });
            messages.Add(new { role = "assistant", content = request.TraditionalChinese ? "我的鍋踩到AOE了，你們準備好就開" : "我的锅踩到AOE了，你们准备好就开" });
            messages.Add(new { role = "user", content = $"<text>{request.Source}</text>" });
        }
        else if (request.Direction == TranslationDirection.ChineseToEnglish)
        {
            messages.Add(new { role = "user", content = "<text>抱歉刚才走慢了踩到AOE了</text>" });
            messages.Add(new { role = "assistant", content = request.TraditionalChinese
                ? "{\"en\":\"mb, moved a bit too slow and got clipped by the AoE\",\"back_cn\":\"我的鍋，剛才走慢了一點吃到AOE了\"}"
                : "{\"en\":\"mb, moved a bit too slow and got clipped by the AoE\",\"back_cn\":\"我的锅，刚才走慢了一点吃到AOE了\"}" });
            messages.Add(new { role = "user", content = $"<text>{request.Source}</text>" });
        }
        else
        {
            messages.Add(new { role = "user", content = "<text>抱歉刚才走慢了踩到AOE了</text>" });
            messages.Add(new { role = "assistant", content = request.TraditionalChinese
                ? "{\"jp\":\"すみません、移動が遅れてAOE踏んじゃいました…\",\"back_cn\":\"不好意思，剛才移動慢了踩到AOE了\"}"
                : "{\"jp\":\"すみません、移動が遅れてAOE踏んじゃいました…\",\"back_cn\":\"不好意思，刚才移动慢了踩到AOE了\"}" });
            messages.Add(new { role = "user", content = $"<text>{request.Source}</text>" });
        }
        return messages;
    }

    private async Task<string> RequestCompletionAsync(ProviderSettings provider, List<object> messages,
        CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = provider.Model,
            ["messages"] = messages,
            ["temperature"] = 0.1,
            ["max_tokens"] = 512,
        };
        // Gemini 2.5 Flash can spend the output budget on thinking before producing chat text.
        // Newer Gemini models and 2.5 Pro do not all accept "none".
        if (IsGemini25Flash(provider)) body["reasoning_effort"] = "none";
        var payload = JsonSerializer.Serialize(body);
        using var message = new HttpRequestMessage(HttpMethod.Post, provider.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(provider.ApiKey))
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);

        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        var responseText = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(FormatHttpError((int)response.StatusCode, responseText), null, response.StatusCode);
        if (responseText.Length > 100_000) throw new InvalidDataException("翻译响应过大。");
        return ParseCompletion(responseText);
    }

    private static bool ContainsKana(string text) =>
        text.Any(ch => ch is (>= '\u3040' and <= '\u309F') or (>= '\u30A0' and <= '\u30FF'));

    private static string CleanTranslatedText(string text)
    {
        var s = text.Trim();
        if (s.StartsWith("<text>", StringComparison.OrdinalIgnoreCase) && s.EndsWith("</text>", StringComparison.OrdinalIgnoreCase))
            s = s[6..^7].Trim();
        return s;
    }

    private static string ParseCompletion(string body)
    {
        using var document = JsonDocument.Parse(body);
        var choices = document.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() == 0) throw new InvalidDataException("翻译接口没有返回候选结果。");
        var content = choices[0].GetProperty("message").GetProperty("content");
        if (content.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("翻译接口返回了不支持的内容格式。");
        var value = content.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException("翻译接口返回空内容。");
        return value;
    }

    private static string BuildSystemPrompt(TranslationRequest request)
    {
        var hints = request.Terminology.Count > 0
            ? "\n必须严格遵守的 FF14 术语表：\n" + string.Join("\n", request.Terminology.Take(12))
            : string.Empty;
        var cnName = request.TraditionalChinese ? "繁體中文（台灣/港澳 FF14 玩家習慣用語）" : "简体中文";
        return request.Direction switch
        {
            TranslationDirection.JapaneseToChinese =>
                $"你是 FF14 国际服聊天纯文本直译器，不是聊天机器人。只输出 <text> 标签内原文的唯一一条{cnName}直译，一句话给结果。严禁用 / 给出多个备选译文，严禁回复对方、寒暄、解释、加括号备注、输出日文假名，或混用其他游戏（如怪物猎人）的术语。严格保留 {{PL_0}} 这类占位符及其顺序。" + hints,
            TranslationDirection.EnglishToChinese =>
                $"你是 FF14 国际服英文聊天纯文本直译器，不是聊天机器人。只输出 <text> 标签内英文的唯一一条{cnName}直译，一句话给结果。严禁用 / 给出多个备选译文，严禁回复对方、寒暄或解释。严格保留 {{PL_0}} 这类占位符及其顺序。" + hints,
            TranslationDirection.ChineseToEnglish =>
                $"你是 FF14 国际服聊天纯文本直译器，不是聊天机器人。将 <text> 内中文译为自然简洁的国际服英文玩家聊天口语，优先使用 FF14 英文通用黑话（如 w2w, TB, invuln, swap, stack, spread, mb, tyfp）。只输出 JSON：{{\"en\":\"英文译文\",\"back_cn\":\"直译回{cnName}\"}}，严禁附加任何解释。" + hints,
            _ =>
                $"你是 FF14 国际服聊天纯文本直译器，不是聊天机器人。将 <text> 内中文译为自然礼貌的日服聊天口语（常用です/ます或柔和结尾），优先使用日服通用黑话与职业简称。只输出 JSON：{{\"jp\":\"日文译文\",\"back_cn\":\"直译回{cnName}\"}}，严禁附加任何解释。" + hints,
        };
    }

    private static void ValidateProvider(ProviderSettings provider, bool requireModel = true)
    {
        if (!Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("API 地址须为 HTTPS，或本机 HTTP 地址。");
        if (requireModel && string.IsNullOrWhiteSpace(provider.Model)) throw new ArgumentException("模型名称为空。");
    }

    private static string FormatHttpError(int statusCode, string body)
    {
        var detail = ExtractErrorMessage(body);
        return string.IsNullOrWhiteSpace(detail)
            ? $"翻译接口返回 HTTP {statusCode}。"
            : $"翻译接口返回 HTTP {statusCode}：{detail}";
    }

    private static string ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.String) return Truncate(err.GetString());
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                        return Truncate(msg.GetString());
                }
                if (root.TryGetProperty("message", out var topMsg) && topMsg.ValueKind == JsonValueKind.String)
                    return Truncate(topMsg.GetString());
            }
        }
        catch (JsonException) { }
        return Truncate(body);
    }

    private static string Truncate(string? text, int max = 180)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var compact = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return compact.Length <= max ? compact : compact[..max] + "...";
    }

    private static IReadOnlyList<string> ParseModelIds(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idProp) || idProp.ValueKind != JsonValueKind.String) continue;
                var id = idProp.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (id.StartsWith("models/", StringComparison.OrdinalIgnoreCase)) id = id[7..];
                list.Add(id);
            }
        }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static bool IsGemini25Flash(ProviderSettings provider) =>
        Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out var uri) &&
        uri.Host.Equals("generativelanguage.googleapis.com", StringComparison.OrdinalIgnoreCase) &&
        provider.Model.StartsWith("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase);

    private static string MakeKey(TranslationRequest request, ProviderSettings provider)
    {
        var raw = string.Join('\u001f', request.Direction, request.TraditionalChinese, request.Source,
            string.Join('\u001e', request.Terminology), provider.BaseUrl, provider.Model, provider.ApiKey);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private bool TryGetCached(string key, out TranslationResult value)
    {
        lock (cacheLock)
        {
            if (cache.TryGetValue(key, out var node))
            {
                lru.Remove(node);
                lru.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = null!;
        return false;
    }

    private void PutCached(string key, TranslationResult value)
    {
        lock (cacheLock)
        {
            if (cache.TryGetValue(key, out var existing)) lru.Remove(existing);
            var node = lru.AddFirst((key, value));
            cache[key] = node;
            while (cache.Count > cacheCapacity)
            {
                var tail = lru.Last!;
                cache.Remove(tail.Value.Key);
                lru.RemoveLast();
            }
        }
    }

    private static void TrimContext(ContextBucket bucket, DateTimeOffset now)
    {
        while (bucket.Messages.TryPeek(out var oldest) && now - oldest.At > ContextLifetime)
            bucket.Messages.Dequeue();
    }

    private sealed class ContextBucket
    {
        public object Sync { get; } = new();
        public Queue<(DateTimeOffset At, string Text)> Messages { get; } = new();
    }
}
