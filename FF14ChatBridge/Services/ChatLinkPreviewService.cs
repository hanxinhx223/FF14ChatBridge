using System.Collections.Concurrent;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;

namespace FF14ChatBridge.Services;

public sealed class ChatLinkPreviewService : IDisposable
{
    private const uint BaseCommandId = 101;
    private const uint SlotCount = 8;

    private readonly IChatGui chat;
    private readonly IFramework framework;
    private readonly ChatSendService sender;
    private readonly ChatInputReader inputReader;
    private readonly RecursionGuard guard;
    private readonly IPluginLog log;
    private readonly DalamudLinkPayload[] payloads = new DalamudLinkPayload[SlotCount];
    private readonly ConcurrentDictionary<uint, PendingSend> slots = new();
    private int nextSlot = -1;
    private uint latestCommandId;
    private bool disposed;

    public ChatLinkPreviewService(IChatGui chat, IFramework framework, ChatSendService sender,
        ChatInputReader inputReader, RecursionGuard guard, IPluginLog log)
    {
        this.chat = chat;
        this.framework = framework;
        this.sender = sender;
        this.inputReader = inputReader;
        this.guard = guard;
        this.log = log;
        for (uint i = 0; i < SlotCount; i++)
        {
            var id = BaseCommandId + i;
            payloads[i] = chat.AddChatLinkHandler(id, OnLinkClicked);
        }
    }

    public async Task PrintPreviewAsync(ChatTarget target, string japanese, string? backChinese)
    {
        if (disposed || string.IsNullOrWhiteSpace(japanese)) return;
        var slotIndex = (uint)(Interlocked.Increment(ref nextSlot) % (int)SlotCount);
        var commandId = BaseCommandId + slotIndex;
        slots[commandId] = new PendingSend(target, japanese, DateTimeOffset.UtcNow);
        Volatile.Write(ref latestCommandId, commandId);

        var channelTag = target switch
        {
            ChatTarget.Say => "/s",
            ChatTarget.Party => "/p",
            ChatTarget.Alliance => "/a",
            ChatTarget.FreeCompany => "/fc",
            _ => "当前",
        };

        var builder = new SeStringBuilder()
            .AddUiForeground(37)
            .AddText($"{RecursionGuard.Marker}[待发·{channelTag}] ")
            .AddUiForegroundOff()
            .AddText(japanese);
        if (!string.IsNullOrWhiteSpace(backChinese))
            builder.AddUiForeground(8).AddText($"（{backChinese}）").AddUiForegroundOff();

        builder
            .AddText(" ")
            .Add(payloads[slotIndex])
            .AddUiForeground(45)
            .AddText("[点此发送]")
            .AddUiForegroundOff()
            .Add(RawPayload.LinkTerminator);

        var message = builder.Build();
        var plain = message.TextValue;
        await framework.RunOnFrameworkThread(() =>
        {
            if (disposed) return;
            guard.Mark(plain);
            chat.Print(new XivChatEntry { Type = XivChatType.Echo, Message = message });
        }).ConfigureAwait(false);
    }

    public async Task PrintSentNoticeAsync(string japanese, string? backChinese)
    {
        if (disposed || string.IsNullOrWhiteSpace(japanese)) return;
        var builder = new SeStringBuilder()
            .AddUiForeground(45)
            .AddText($"{RecursionGuard.Marker}[已发] ")
            .AddUiForegroundOff()
            .AddText(japanese);
        if (!string.IsNullOrWhiteSpace(backChinese))
            builder.AddUiForeground(8).AddText($"（{backChinese}）").AddUiForegroundOff();

        var message = builder.Build();
        var plain = message.TextValue;
        await framework.RunOnFrameworkThread(() =>
        {
            if (disposed) return;
            guard.Mark(plain);
            chat.Print(new XivChatEntry { Type = XivChatType.Echo, Message = message });
        }).ConfigureAwait(false);
    }

    public Task<bool> SendLatestAsync()
    {
        var id = Volatile.Read(ref latestCommandId);
        if (id == 0)
        {
            chat.PrintError("[译] 当前没有待发送的译文。");
            return Task.FromResult(false);
        }
        return SendSlotAsync(id);
    }

    private void OnLinkClicked(uint commandId, SeString seString)
    {
        if (disposed) return;
        _ = SendSlotAsync(commandId);
    }

    private async Task<bool> SendSlotAsync(uint commandId)
    {
        if (!slots.TryRemove(commandId, out var pending))
        {
            await framework.RunOnFrameworkThread(() =>
            {
                if (!disposed) chat.PrintError("[译] 该条译文已发送或已过期。");
            }).ConfigureAwait(false);
            return false;
        }
        if (DateTimeOffset.UtcNow - pending.CreatedAt > TimeSpan.FromMinutes(3))
        {
            await framework.RunOnFrameworkThread(() =>
            {
                if (!disposed) chat.PrintError("[译] 该条译文已过期，请重新翻译。");
            }).ConfigureAwait(false);
            return false;
        }
        try
        {
            var sent = await sender.SendAsync(pending.Target, pending.Japanese).ConfigureAwait(false);
            if (sent)
                await framework.RunOnFrameworkThread(() => { if (!disposed) inputReader.ClearInput(); }).ConfigureAwait(false);
            return sent;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to send pending chat link translation.");
            return false;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        slots.Clear();
        chat.RemoveChatLinkHandler();
    }

    private sealed record PendingSend(ChatTarget Target, string Japanese, DateTimeOffset CreatedAt);
}
