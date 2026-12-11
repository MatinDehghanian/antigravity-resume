using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal static class QuestionPolicy
{
    internal const string Reply = "Please use the option you recommended and continue with the current task. Ask me before any destructive action, change to permissions, external transmission, or other action requiring explicit approval.";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Recommendation = new Regex(
        @"\b(?:i (?:would )?(?:recommend|suggest|propose|prefer)|my recommendation|recommended (?:option|approach)|my suggestion)\b|پیشنهاد(?:م| من| می.کنم)|گزینه.?ی پیشنهادی", Options);
    private static readonly Regex DirectedQuestion = new Regex(
        @"\b(?:should i|shall i|would you (?:like|prefer)|do you (?:want|prefer|agree)|what (?:would you|do you)|which (?:option|approach|would you|do you)|is that (?:okay|ok)|does that work)\b|آیا|مایل(?:ید| هستید)|می.خواه(?:ی|ید)|می.خوای|ترجیح می.د(?:ی|ید)|موافق(?:ی|ید)|کدام گزینه", Options);
    private static readonly Regex Sensitive = new Regex(
        @"\b(?:permission|sandbox|privilege|destructive|irreversible|sudo|administrator|force[ -]?push|delete|wipe|erase|drop (?:the |a )?(?:db|database|table)|overwrite|credential|password|secret|pay(?:ment)?|purchase|credit card|publish|upload|deploy|send (?:an? |the )?(?:email|message)|share (?:the |a )?(?:file|data|link)|exploit|payload|vulnerability reproduction|offensive|bypass)\b|مجوز|دسترسی(?: مدیریتی)?|رمز عبور|پرداخت|خرید|حذف|پاک کردن|انتشار|آپلود|ارسال (?:ایمیل|پیام|فایل)|دور زدن", Options);
    private static readonly Regex RecommendedLabel = new Regex(
        @"(?:\(\s*recommended\s*\)|\b(?:recommended|پیشنهادی)\s*[:：]|\bپیشنهادی\s*\))", Options);

    internal static bool IsRecommendation(string text)
    {
        return RecommendedLabel.IsMatch(text ?? "");
    }

    internal static bool IsSensitive(string text)
    {
        return Sensitive.IsMatch(text ?? "");
    }

    internal static bool IsTextQuestion(string response)
    {
        if (!IsQuestion(response) || IsSensitive(response))
            return false;
        string tail = response.Length <= 1600 ? response : response.Substring(response.Length - 1600);
        return Recommendation.IsMatch(tail);
    }

    internal static bool IsQuestion(string response)
    {
        if (String.IsNullOrWhiteSpace(response))
            return false;
        string tail = response.Length <= 1600 ? response : response.Substring(response.Length - 1600);
        int mark = tail.LastIndexOfAny(new[] { '?', '؟' });
        if (mark < 0)
            return false;
        int start = Math.Max(0, mark - 380);
        return DirectedQuestion.IsMatch(tail.Substring(start, mark - start)) &&
            String.IsNullOrWhiteSpace(tail.Substring(mark + 1));
    }

    internal static string Key(string value)
    {
        using (var hash = SHA256.Create())
            return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }
}
