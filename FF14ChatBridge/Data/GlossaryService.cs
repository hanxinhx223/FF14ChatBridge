using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FF14ChatBridge.Data;

public sealed class GlossaryDocument
{
    public string Version { get; set; } = "1";
    public List<GlossaryTerm> Terms { get; set; } = [];
    public List<GlossaryPhrase> Phrases { get; set; } = [];
}

public sealed class GlossaryTerm
{
    public string Jp { get; set; } = string.Empty;
    public string Cn { get; set; } = string.Empty;
    public List<string> Aliases { get; set; } = [];
    public string Category { get; set; } = string.Empty;
}

public sealed class GlossaryPhrase
{
    public string Category { get; set; } = string.Empty;
    public string Cn { get; set; } = string.Empty;
    public string Jp { get; set; } = string.Empty;
    public List<string> Alts { get; set; } = [];
    public bool ExactMatch { get; set; }
}

public sealed class GlossaryService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly Dictionary<string, GlossaryPhrase> exactPhrases = new(StringComparer.OrdinalIgnoreCase);

    public string? CustomLoadError { get; private set; }

    public GlossaryService(string bundledPath, string? overridePath = null)
    {
        var bundled = Load(bundledPath);
        var terms = bundled.Terms.ToDictionary(x => Normalize(x.Jp), StringComparer.OrdinalIgnoreCase);
        var phrases = bundled.Phrases.ToDictionary(x => Normalize(x.Jp), StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
        {
            try
            {
                var custom = Load(overridePath);
                foreach (var term in custom.Terms.Where(x => !string.IsNullOrWhiteSpace(x.Jp)))
                    terms[Normalize(term.Jp)] = term;
                foreach (var phrase in custom.Phrases.Where(x => !string.IsNullOrWhiteSpace(x.Jp)))
                    phrases[Normalize(phrase.Jp)] = phrase;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or ArgumentException)
            {
                CustomLoadError = ex.Message;
            }
        }

        Terms = terms.Values.ToArray();
        Phrases = phrases.Values.ToArray();
        foreach (var phrase in Phrases.Where(x => x.ExactMatch))
        {
            exactPhrases[Normalize(phrase.Jp)] = phrase;
            foreach (var alt in phrase.Alts.Where(x => !string.IsNullOrWhiteSpace(x)))
                exactPhrases[Normalize(alt)] = phrase;
        }
    }

    public IReadOnlyList<GlossaryTerm> Terms { get; }
    public IReadOnlyList<GlossaryPhrase> Phrases { get; }

    public string? FindExactChinese(string Japanese) =>
        exactPhrases.TryGetValue(Normalize(Japanese), out var phrase) ? phrase.Cn : null;

    public IReadOnlyList<GlossaryTerm> FindJapaneseTerms(string input, int max = 12)
    {
        var normalized = input.Normalize(NormalizationForm.FormKC);
        return Terms.Where(term => MatchesAnyNormalized(normalized, new[] { term.Jp }.Concat(term.Aliases)))
            .OrderByDescending(term => term.Jp.Length)
            .Take(Math.Clamp(max, 0, 12))
            .ToArray();
    }

    public IReadOnlyList<string> FindChineseHints(string input, int max = 12)
    {
        var hints = new List<string>();
        foreach (var term in Terms)
        {
            if (term.Cn.Split('/').Any(part => part.Length > 1 && input.Contains(part, StringComparison.OrdinalIgnoreCase)))
                hints.Add($"{term.Cn} → {term.Jp}");
            if (hints.Count >= max) return hints;
        }

        foreach (var phrase in Phrases)
        {
            if (phrase.Cn.Length > 1 && input.Contains(phrase.Cn, StringComparison.OrdinalIgnoreCase))
                hints.Add($"{phrase.Cn} → {phrase.Jp}");
            if (hints.Count >= max) break;
        }
        return hints;
    }

    public IReadOnlyList<GlossaryPhrase> SearchPhrases(string search, string? category = null) =>
        Phrases.Where(p => (category is null || p.Category == category) &&
                           (string.IsNullOrWhiteSpace(search) || p.Cn.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                            p.Jp.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                            p.Alts.Any(a => a.Contains(search, StringComparison.OrdinalIgnoreCase))))
            .ToArray();

    public static string TermHash(IEnumerable<string> hints)
    {
        var joined = string.Join('\n', hints);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }

    public static string Normalize(string value) =>
        Regex.Replace(value.Normalize(NormalizationForm.FormKC).Trim(), @"\s+", " ");

    private static bool MatchesAnyNormalized(string normalized, IEnumerable<string> values)
    {
        foreach (var raw in values.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var term = raw.Normalize(NormalizationForm.FormKC);
            if (term.All(ch => ch <= 127 && char.IsLetterOrDigit(ch)))
            {
                if (Regex.IsMatch(normalized, $@"(?<![A-Za-z0-9]){Regex.Escape(term)}(?![A-Za-z0-9])", RegexOptions.IgnoreCase))
                    return true;
            }
            else if (term.Length == 1)
            {
                if (MatchesSingleCjkOrKanaTerm(normalized, term[0])) return true;
            }
            else if (normalized.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // 防止单字片假名/汉字简称（如 リ/ナ/ガ/モ/白/黒/主）误伤普通词（如 クリア、ありがとう、白い）
    private static bool MatchesSingleCjkOrKanaTerm(string text, char target)
    {
        var idx = text.IndexOf(target);
        while (idx >= 0)
        {
            var prev = idx > 0 ? text[idx - 1] : '\0';
            var next = idx + 1 < text.Length ? text[idx + 1] : '\0';
            var isKanaTarget = target is (>= '\u3040' and <= '\u30FF');
            var prevBlocks = isKanaTarget
                ? IsKana(prev)
                : IsKana(prev) && prev is not ('で' or 'は' or 'が' or 'の' or 'と' or 'を' or 'に');
            var nextBlocks = isKanaTarget
                ? IsKana(next) || next == 'ー'
                : next is 'い' or 'く' or 'さ' or 'な' or 'っ' or 'し' or 'た' or 'て' or 'る';
            if (!prevBlocks && !nextBlocks) return true;
            idx = text.IndexOf(target, idx + 1);
        }
        return false;
    }

    private static bool IsKana(char ch) => ch is (>= '\u3040' and <= '\u30FF');

    private static GlossaryDocument Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<GlossaryDocument>(stream, JsonOptions)
            ?? throw new InvalidDataException($"Invalid glossary: {path}");
    }
}
