using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace FF14ChatBridge.Services;

public sealed class ChatSendService(IFramework framework, IChatGui chat, IPluginLog log)
{
    private long lastSendTicks;

    public async Task<bool> SendAsync(ChatTarget target, string text)
    {
        if (!ChatSendPolicy.TryPrepare(target, text, out var prepared, out var error))
        {
            await framework.RunOnFrameworkThread(() => chat.PrintError($"[译] {error}"));
            return false;
        }
        try
        {
            return await framework.RunOnFrameworkThread(() => SendOnFrameworkThread(prepared));
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to send translated chat message.");
            await framework.RunOnFrameworkThread(() => chat.PrintError("[译] 发送失败。"));
            return false;
        }
    }

    private unsafe bool SendOnFrameworkThread(string prepared)
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (lastSendTicks != 0 && System.Diagnostics.Stopwatch.GetElapsedTime(lastSendTicks, now) < TimeSpan.FromMilliseconds(800))
        {
            chat.PrintError("[译] 发送太快，请稍后再试。");
            return false;
        }
        var ui = UIModule.Instance();
        if (ui is null)
        {
            chat.PrintError("[译] 游戏聊天尚未就绪。");
            return false;
        }
        Utf8String* native = null;
        try
        {
            native = Utf8String.FromString(prepared);
            ui->ProcessChatBoxEntry(native);
            lastSendTicks = now;
            return true;
        }
        finally
        {
            if (native is not null) native->Dtor(true);
        }
    }
}
