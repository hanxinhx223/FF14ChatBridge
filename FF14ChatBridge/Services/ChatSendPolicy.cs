using System.Text;

namespace FF14ChatBridge.Services;

public enum ChatTarget { Current, Say, Party, Alliance, FreeCompany }

public static class ChatSendPolicy
{
    public const int MaximumUtf8Bytes = 450;

    public static bool TryPrepare(ChatTarget target, string? input, out string prepared, out string error)
    {
        prepared = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "消息为空。";
            return false;
        }

        var builder = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (ch is '\r' or '\n' or '\t') builder.Append(' ');
            else if (!char.IsControl(ch) && !char.IsSurrogate(ch)) builder.Append(ch);
        }
        var body = builder.ToString().Trim();
        if (body.Length == 0)
        {
            error = "消息为空。";
            return false;
        }

        if (target == ChatTarget.Current && body.StartsWith('/'))
        {
            error = "当前频道发送内容不能以斜杠命令开头。";
            return false;
        }

        var prefix = target switch
        {
            ChatTarget.Current => string.Empty,
            ChatTarget.Say => "/s ",
            ChatTarget.Party => "/p ",
            ChatTarget.Alliance => "/a ",
            ChatTarget.FreeCompany => "/fc ",
            _ => null,
        };
        if (prefix is null)
        {
            error = "不支持的聊天频道。";
            return false;
        }
        prepared = prefix + body;
        if (Encoding.UTF8.GetByteCount(prepared) > MaximumUtf8Bytes)
        {
            prepared = string.Empty;
            error = $"消息超过 {MaximumUtf8Bytes} 字节限制。";
            return false;
        }
        return true;
    }

    public static bool TryParsePrefix(string raw, ChatTarget defaultTarget, out ChatTarget target, out string body)
    {
        target = defaultTarget;
        if (!Enum.IsDefined(defaultTarget))
        {
            body = string.Empty;
            return false;
        }
        body = raw.Trim();
        if (!body.StartsWith('/')) return true;
        var space = body.IndexOf(' ');
        if (space <= 1) return false;
        var command = body[..space].ToLowerInvariant();
        target = command switch
        {
            "/s" or "/say" => ChatTarget.Say,
            "/p" or "/party" => ChatTarget.Party,
            "/a" or "/alliance" => ChatTarget.Alliance,
            "/fc" or "/freecompany" => ChatTarget.FreeCompany,
            _ => (ChatTarget)(-1),
        };
        body = body[(space + 1)..].Trim();
        return Enum.IsDefined(target) && body.Length > 0;
    }
}
