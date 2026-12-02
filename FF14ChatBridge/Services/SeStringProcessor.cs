using System.Text;
using System.Text.RegularExpressions;

namespace FF14ChatBridge.Services;

public readonly record struct SeStringPart<T>(string? Text, T? Payload)
{
    public static SeStringPart<T> FromText(string value) => new(value, default);
    public static SeStringPart<T> FromPayload(T value) => new(null, value);
}

public sealed class SeStringSnapshot<T>
{
    internal SeStringSnapshot(string template, IReadOnlyDictionary<int, T> payloads,
        IReadOnlyList<SeStringPart<T>> originalParts)
    {
        Template = template;
        Payloads = payloads;
        OriginalParts = originalParts;
    }

    public string Template { get; }
    public IReadOnlyDictionary<int, T> Payloads { get; }
    public IReadOnlyList<SeStringPart<T>> OriginalParts { get; }
}

public static partial class SeStringProcessor
{
    [GeneratedRegex(@"\{PL_(\d+)\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\{PL[^}\r\n]*\}|\{PL_[0-9A-Za-z]*")]
    private static partial Regex BrokenPlaceholderRegex();

    public static SeStringSnapshot<T> Extract<T>(IEnumerable<SeStringPart<T>> parts)
    {
        var originals = parts.ToArray();
        var payloads = new Dictionary<int, T>();
        var text = new StringBuilder();
        foreach (var part in originals)
        {
            if (part.Text is { } plain)
            {
                if (PlaceholderRegex().IsMatch(plain))
                    throw new ArgumentException("Source text contains a reserved payload placeholder.");
                text.Append(plain);
            }
            else if (part.Payload is { } payload)
            {
                var id = payloads.Count;
                payloads[id] = payload;
                text.Append("{PL_").Append(id).Append('}');
            }
        }
        return new SeStringSnapshot<T>(text.ToString(), payloads, originals);
    }

    public static bool TryRestore<T>(SeStringSnapshot<T> snapshot, string translated,
        out IReadOnlyList<SeStringPart<T>> result)
    {
        var output = new List<SeStringPart<T>>();
        var seen = new HashSet<int>();
        var position = 0;
        foreach (Match match in PlaceholderRegex().Matches(translated))
        {
            if (!int.TryParse(match.Groups[1].Value, out var id) ||
                !snapshot.Payloads.TryGetValue(id, out var payload) || !seen.Add(id))
            {
                result = [];
                return false;
            }
            if (match.Index > position)
                output.Add(SeStringPart<T>.FromText(translated[position..match.Index]));
            output.Add(SeStringPart<T>.FromPayload(payload));
            position = match.Index + match.Length;
        }
        if (seen.Count != snapshot.Payloads.Count)
        {
            result = [];
            return false;
        }
        if (position < translated.Length)
            output.Add(SeStringPart<T>.FromText(translated[position..]));
        result = output;
        return true;
    }

    public static IReadOnlyList<SeStringPart<T>> RestoreWithFallback<T>(
        SeStringSnapshot<T> snapshot, string translated, out bool usedFallback)
    {
        if (TryRestore(snapshot, translated, out var restored))
        {
            usedFallback = false;
            return restored;
        }

        usedFallback = true;
        var cleaned = BrokenPlaceholderRegex().Replace(translated, string.Empty).Trim();
        var parts = new List<SeStringPart<T>>();
        if (cleaned.Length > 0)
            parts.Add(SeStringPart<T>.FromText(cleaned));
        if (snapshot.Payloads.Count > 0)
        {
            parts.Add(SeStringPart<T>.FromText(" [原链接/原文] "));
            // The text between payloads may be the visible label of a clickable item/map link.
            // Keep the original sequence intact so the link remains usable.
            parts.AddRange(snapshot.OriginalParts);
        }
        return parts;
    }
}
