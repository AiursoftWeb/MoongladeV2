namespace Aiursoft.MoongladeV2.Util;

/// <summary>
/// Lightweight script-based validator that checks whether an AI-generated text
/// actually uses the expected writing system for non-Latin target cultures.
/// </summary>
public static class TranslationScriptValidator
{
    public static bool? HasExpectedScript(string? text, string targetCulture)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(targetCulture))
        {
            return null;
        }

        return targetCulture switch
        {
            "zh-CN" or "zh-TW" or "zh-HK" => HasCjkUnified(text),
            "ja-JP"                       => HasHiraganaOrKatakana(text),
            "ko-KR"                       => HasHangul(text),
            "ar-SA"                       => HasArabic(text),
            "ru-RU" or "uk-UA"            => HasCyrillic(text),
            "th-TH"                       => HasThai(text),
            "el-GR"                       => HasGreek(text),
            "hi-IN"                       => HasDevanagari(text),
            _                             => null
        };
    }

    public static bool IsTranslationLikelyFailed(string? text, string targetCulture)
        => HasExpectedScript(text, targetCulture) == false;

    private static int Threshold(int textLength, int cap = 10)
        => Math.Max(1, Math.Min(cap, textLength / 5));

    private static bool HasCjkUnified(string text)
    {
        var min = Threshold(text.Length);
        var count = 0;
        foreach (var c in text)
        {
            if (c is >= '\u4E00' and <= '\u9FFF' && ++count >= min)
                return true;
        }
        return false;
    }

    private static bool HasHiraganaOrKatakana(string text)
    {
        var min = Threshold(text.Length, cap: 5);
        var count = 0;
        foreach (var c in text)
        {
            if (c is (>= '\u3040' and <= '\u309F') or (>= '\u30A0' and <= '\u30FF'))
            {
                if (++count >= min)
                    return true;
            }
        }
        return false;
    }

    private static bool HasHangul(string text)
    {
        var min = Threshold(text.Length, cap: 5);
        var count = 0;
        foreach (var c in text)
        {
            if (c is >= '\uAC00' and <= '\uD7AF' && ++count >= min)
                return true;
        }
        return false;
    }

    private static bool HasArabic(string text)
    {
        var min = Threshold(text.Length, cap: 5);
        var count = 0;
        foreach (var c in text)
        {
            if (c is >= '\u0600' and <= '\u06FF' && ++count >= min)
                return true;
        }
        return false;
    }

    private static bool HasCyrillic(string text)
    {
        var min = Threshold(text.Length, cap: 5);
        var count = 0;
        foreach (var c in text)
        {
            if (c is >= '\u0400' and <= '\u04FF' && ++count >= min)
                return true;
        }
        return false;
    }

    private static bool HasThai(string text)
    {
        var min = Threshold(text.Length, cap: 5);
        var count = 0;
        foreach (var c in text)
        {
            if (c is >= '\u0E00' and <= '\u0E7F' && ++count >= min)
                return true;
        }
        return false;
    }

    private static bool HasGreek(string text)
    {
        var min = Threshold(text.Length, cap: 5);
        var count = 0;
        foreach (var c in text)
        {
            if (c is >= '\u0370' and <= '\u03FF' && ++count >= min)
                return true;
        }
        return false;
    }

    private static bool HasDevanagari(string text)
    {
        var min = Threshold(text.Length, cap: 5);
        var count = 0;
        foreach (var c in text)
        {
            if (c is >= '\u0900' and <= '\u097F' && ++count >= min)
                return true;
        }
        return false;
    }
}
