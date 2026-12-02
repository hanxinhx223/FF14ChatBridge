using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using FF14ChatBridge.Data;

namespace FF14ChatBridge.Services;

public sealed class ChatReceiveService : IDisposable
{
    private readonly IChatGui chat;
    private readonly IFramework framework;
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly Configuration config;
    private readonly GlossaryService glossary;
    private readonly TranslationClient translator;
    private readonly RecursionGuard guard;
    private readonly CancellationTokenSource shutdown = new();
    private int pendingTranslations;
    private long lastFailureNoticeMilliseconds;
    private bool disposed;

    public ChatReceiveService(IChatGui chat, IFramework framework, IObjectTable objects, IPluginLog log,
        Configuration config, GlossaryService glossary, TranslationClient translator, RecursionGuard guard)
    {
        this.chat = chat;
        this.framework = framework;
        this.objects = objects;
        this.log = log;
        this.config = config;
        this.glossary = glossary;
        this.translator = translator;
        this.guard = guard;
        chat.ChatMessage += OnChatMessage;
    }

    private void OnChatMessage(IHandleableChatMessage message)
    {
        if (disposed || !config.EnabledChannels.Contains(message.LogKind)) return;
        try
        {
            var sender = message.Sender.TextValue;
            var ownName = objects.LocalPlayer?.Name.TextValue;
            var payloadName = message.Sender.Payloads.OfType<PlayerPayload>().FirstOrDefault()?.PlayerName;
            if (SenderIdentity.IsOwnMessage(sender, payloadName, ownName)) return;
            var originalText = message.Message.TextValue;
            if (guard.IsOwnTranslation(originalText)) return;
            if (config.SkipMacroSpam && originalText.Count(ch => ch == '\n') >= 4) return;
            TranslationDirection direction;
            if (config.TranslateIncomingJapanese && LanguageFilter.LooksJapanese(originalText, glossary))
                direction = TranslationDirection.JapaneseToChinese;
            else if (config.TranslateIncomingEnglish && LanguageFilter.LooksEnglish(originalText))
                direction = TranslationDirection.EnglishToChinese;
            else
                return;

            var parts = message.Message.Payloads.Select(p => p is TextPayload text
                ? SeStringPart<Payload>.FromText(text.Text ?? string.Empty)
                : SeStringPart<Payload>.FromPayload(p)).ToArray();
            var snapshot = SeStringProcessor.Extract(parts);
            var source = snapshot.Template;
            if (string.IsNullOrWhiteSpace(source)) return;
            var channel = (int)message.LogKind;
            var exact = direction == TranslationDirection.JapaneseToChinese &&
                        config.OutputChinese == ChineseVariant.Simplified &&
                        snapshot.Payloads.Count == 0
                ? glossary.FindExactChinese(source)
                : null;
            var cancellationToken = shutdown.Token;
            if (Interlocked.Increment(ref pendingTranslations) > 32)
            {
                Interlocked.Decrement(ref pendingTranslations);
                return;
            }
            var priorContext = translator.GetRecentContext(channel);
            translator.RecordContext(channel, source);
            _ = Task.Run(async () =>
            {
                try { await TranslateAndPrintAsync(sender, channel, direction, snapshot, exact, priorContext, cancellationToken).ConfigureAwait(false); }
                finally { Interlocked.Decrement(ref pendingTranslations); }
            });
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to inspect incoming chat message.");
        }
    }

    private async Task TranslateAndPrintAsync(string sender, int channel, TranslationDirection direction,
        SeStringSnapshot<Payload> snapshot, string? exact, IReadOnlyList<string> priorContext, CancellationToken cancellationToken)
    {
        try
        {
            var result = exact is not null
                ? new TranslationResult(exact)
                : await translator.TranslateAsync(new TranslationRequest(
                    direction, snapshot.Template,
                    glossary.FindJapaneseTerms(snapshot.Template).Select(x => $"{x.Jp} → {x.Cn}").ToArray(),
                    channel, priorContext, config.OutputChinese == ChineseVariant.Traditional),
                    cancellationToken).ConfigureAwait(false);
            var restored = SeStringProcessor.RestoreWithFallback(snapshot, result.Text, out var usedFallback);
            if (usedFallback)
            {
                log.Warning("Translation changed a chat payload placeholder; appended original linked text and payloads.");
            }
            var builder = new SeStringBuilder()
                .AddUiForeground((ushort)Math.Clamp(config.TranslationColor, 1, ushort.MaxValue))
                .AddText(RecursionGuard.Marker)
                .AddUiForegroundOff();
            if (config.ShowSender && !string.IsNullOrWhiteSpace(sender)) builder.AddText($"[{sender}] ");
            foreach (var part in restored)
            {
                if (part.Text is { } text) builder.AddText(text);
                else if (part.Payload is { } payload) builder.Add(payload);
            }
            var output = builder.Build();
            var plain = output.TextValue;
            if (cancellationToken.IsCancellationRequested) return;
            await framework.RunOnFrameworkThread(() =>
            {
                if (disposed) return;
                guard.Mark(plain);
                chat.Print(new XivChatEntry { Type = XivChatType.Echo, Message = output });
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            log.Warning(ex, "Incoming chat translation failed.");
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var prior = Interlocked.Read(ref lastFailureNoticeMilliseconds);
            if (now - prior < 30_000 || Interlocked.CompareExchange(ref lastFailureNoticeMilliseconds, now, prior) != prior)
                return;
            try { await framework.RunOnFrameworkThread(() => { if (!disposed) chat.PrintError("[译] 翻译失败，请检查 API 设置。"); }).ConfigureAwait(false); }
            catch (Exception printError) { log.Warning(printError, "Could not print translation error."); }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        chat.ChatMessage -= OnChatMessage;
        shutdown.Cancel();
        shutdown.Dispose();
    }
}
