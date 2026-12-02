using System.Text.RegularExpressions;
using FF14ChatBridge.Data;

namespace FF14ChatBridge.Services;

public static partial class LanguageFilter
{
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:PT|MT|ST|H1|H2|D1|D2|D3|D4|PH|BH|LB|RC|PF|RF|CF|@1|乙)(?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex CommonShortcuts();

    [GeneratedRegex(@"[A-Za-z]{2,}")]
    private static partial Regex EnglishWord();

    public static bool LooksJapanese(string text, GlossaryService glossary)
    {
        var compact = text.Trim();
        if (compact.Length == 0) return false;
        if (compact.Any(ch => ch is >= '\u3040' and <= '\u30ff')) return true;
        if (glossary.FindExactChinese(compact) is not null) return true;
        if (CommonShortcuts().IsMatch(compact)) return true;
        return false;
    }

    public static bool LooksEnglish(string text)
    {
        var compact = text.Trim();
        if (compact.Length < 2) return false;
        // 含假名或中文汉字则不视为纯英文消息
        if (compact.Any(ch => ch is (>= '\u3040' and <= '\u30ff') or (>= '\u4e00' and <= '\u9fff')))
            return false;
        return EnglishWord().IsMatch(compact);
    }
}
