namespace FF14ChatBridge.Services;

public static class SenderIdentity
{
    public static bool IsOwnMessage(string senderText, string? playerPayloadName, string? ownName)
    {
        if (string.IsNullOrWhiteSpace(ownName)) return false;
        if (!string.IsNullOrWhiteSpace(playerPayloadName))
            return StripGameIcons(playerPayloadName).Equals(ownName, StringComparison.OrdinalIgnoreCase);

        var cleaned = StripGameIcons(senderText);
        return cleaned.Equals(ownName, StringComparison.OrdinalIgnoreCase) ||
               cleaned.StartsWith(ownName + "@", StringComparison.OrdinalIgnoreCase);
    }

    // 剥离 FF14 私有区图标字符（如小队序号 ①②③ 和跨服世界图标 U+E000..U+F8FF）
    private static string StripGameIcons(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        Span<char> buffer = stackalloc char[value.Length];
        var len = 0;
        foreach (var ch in value)
        {
            if (ch is >= '\uE000' and <= '\uF8FF') continue;
            buffer[len++] = ch;
        }
        return new string(buffer[..len]).Trim();
    }
}
