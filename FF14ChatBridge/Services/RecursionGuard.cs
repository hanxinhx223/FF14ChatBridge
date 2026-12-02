using System.Collections.Concurrent;

namespace FF14ChatBridge.Services;

public sealed class RecursionGuard
{
    public const string Marker = "[译]";
    private readonly ConcurrentDictionary<string, DateTimeOffset> recent = new(StringComparer.Ordinal);
    private readonly TimeSpan lifetime = TimeSpan.FromMinutes(2);

    public void Mark(string text)
    {
        var now = DateTimeOffset.UtcNow;
        recent[text] = now + lifetime;
        if (recent.Count > 256)
        {
            foreach (var item in recent.Where(x => x.Value < now)) recent.TryRemove(item.Key, out _);
        }
    }

    public bool IsOwnTranslation(string text)
    {
        if (text.StartsWith(Marker, StringComparison.Ordinal)) return true;
        if (!recent.TryGetValue(text, out var until)) return false;
        if (until >= DateTimeOffset.UtcNow) return true;
        recent.TryRemove(text, out _);
        return false;
    }
}
