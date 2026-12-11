using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

internal static class QuotaParser
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string DurationUnit = @"(?:weeks?|days?|hours?|hrs?|minutes?|mins?|seconds?|secs?|[wdhms])(?![a-z])";
    private const string DurationAmount = @"[0-9]+(?:\.[0-9]+)?|an?(?=\s)";
    private const string DurationPart = "(?:" + DurationAmount + @")\s*" + DurationUnit;
    private const string DurationJoin = @"(?:[\s,]+(?:and\s+)?|(?<=[wdhms])(?=[0-9]))";
    private const string DurationValue = DurationPart + "(?:" + DurationJoin + DurationPart + ")*";
    private const string DurationEnd = @"(?![0-9a-z]|[\s,]*[-+]\s*[0-9]|[.,][0-9]|[\s,]+(?:and\s+)?[0-9])";
    private const string ResetIn = @"(?:reset(?:s|ting)?\s+in|refresh(?:es|ing)?\s+in|renew(?:s|ing)?\s+in|resume\s+using\s+this\s+model\s+in)";
    private const string RetryIn = @"(?:retry\s+in|try\s+again\s+in|please\s+wait)";
    private const string ResetAt = @"(?:reset(?:s|ting)?|refresh(?:es|ing)?|renew(?:s|ing)?|resume\s+using\s+this\s+model)";
    private const string RetryAt = @"(?:can\s+)?try\s+again";
    private const string Month = @"(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|jun(?:e)?|jul(?:y)?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\.?";
    private const string Date = @"(?:[0-9]{4}-[0-9]{2}-[0-9]{2}|[0-9]{1,2}[/.-][0-9]{1,2}[/.-][0-9]{4}|" +
        Month + @"\s+[0-9]{1,2},?\s+[0-9]{4}|[0-9]{1,2}\s+" + Month + @"\s+[0-9]{4})";
    private const string Clock = @"[0-9]{1,2}:[0-9]{2}(?::[0-9]{2}(?:\.[0-9]{1,7})?)?(?:\s*[ap]\.?m\.?)?";
    private const string ExplicitZone = @"(?:Z|UTC|GMT|[+-][0-9]{2}:?[0-9]{2})";
    private const string Timestamp = Date + @"(?:T|\s*(?:,|\bat\b)\s*|\s+)" + Clock + @"(?:\s*" + ExplicitZone + @")?";
    private static readonly Regex QuotaContext = new Regex(@"\b(?:quota|(?:usage|rate|daily|weekly)\s+limit)\b", Options);
    private static readonly Regex DirectionMarks = new Regex(@"[\u200e\u200f\u202a-\u202e\u2066-\u2069]");
    private static readonly Regex RelativeReset = CreateRelativeRegex(ResetIn);
    private static readonly Regex RelativeRetry = CreateRelativeRegex(ResetIn + "|" + RetryIn);
    private static readonly Regex AbsoluteReset = CreateAbsoluteRegex(ResetAt);
    private static readonly Regex AbsoluteRetry = CreateAbsoluteRegex(ResetAt + "|" + RetryAt);
    private static readonly Regex DurationToken = new Regex("(?<amount>" + DurationAmount + @")\s*(?<unit>" + DurationUnit + ")", Options);
    private static readonly Regex ZoneSuffix = new Regex(ExplicitZone + "$", Options);
    private static readonly Regex UtcSuffix = new Regex("UTC$", Options);
    private static readonly Regex AtDateTimeSeparator = new Regex(@"\s+at\s+", Options);
    private static readonly Dictionary<char, int> SecondsPerUnit = new Dictionary<char, int>
    {
        { 'w', 604800 }, { 'd', 86400 }, { 'h', 3600 }, { 'm', 60 }, { 's', 1 }
    };

    public static DateTimeOffset? GetResetUtc(string text, DateTimeOffset now)
    {
        if (String.IsNullOrWhiteSpace(text))
            return null;

        text = DirectionMarks.Replace(text, "");
        bool hasQuotaContext = QuotaContext.IsMatch(text);
        Regex absolutePattern = hasQuotaContext ? AbsoluteRetry : AbsoluteReset;
        Regex relativePattern = hasQuotaContext ? RelativeRetry : RelativeReset;
        var absoluteTimes = new HashSet<DateTimeOffset>();
        var relativeTimes = new HashSet<DateTimeOffset>();
        foreach (Match match in absolutePattern.Matches(text))
        {
            DateTimeOffset? time = ParseTimestamp(match.Groups["value"].Value, now);
            if (time.HasValue)
                absoluteTimes.Add(time.Value);
        }
        foreach (Match match in relativePattern.Matches(text))
        {
            DateTimeOffset? time = ParseDuration(match.Groups["value"].Value, now);
            if (time.HasValue)
                relativeTimes.Add(time.Value);
        }

        if (absoluteTimes.Count > 1 || relativeTimes.Count > 1)
            return null;
        if (absoluteTimes.Count == 0)
            return relativeTimes.Count == 1 ? relativeTimes.First() : (DateTimeOffset?)null;

        DateTimeOffset absoluteTime = absoluteTimes.First();
        if (relativeTimes.Count == 1 && (absoluteTime - relativeTimes.First()).Duration() > TimeSpan.FromMinutes(2))
            return null;
        return absoluteTime;
    }

    private static Regex CreateRelativeRegex(string labels)
    {
        return new Regex(@"\b(?:" + labels + @")\s*:?\s*(?<value>" + DurationValue + ")" + DurationEnd, Options);
    }

    private static Regex CreateAbsoluteRegex(string labels)
    {
        return new Regex(@"\b(?:" + labels + @")\s+(?:on|at|after|by)\s*:?\s*(?<value>" + Timestamp + @")(?![0-9a-z:]|\.[0-9])", Options);
    }

    private static DateTimeOffset? ParseTimestamp(string value, DateTimeOffset now)
    {
        value = AtDateTimeSeparator.Replace(value, " ");
        var cultures = new[] { CultureInfo.CurrentCulture, CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("en-GB") };
        bool hasZone = ZoneSuffix.IsMatch(value);
        foreach (CultureInfo culture in cultures)
        {
            if (hasZone)
            {
                DateTimeOffset zonedTime;
                if (DateTimeOffset.TryParse(UtcSuffix.Replace(value, "GMT"), culture, DateTimeStyles.AllowWhiteSpaces, out zonedTime))
                    return zonedTime.ToUniversalTime();
                continue;
            }

            DateTime wallTime;
            if (!DateTime.TryParse(value, culture, DateTimeStyles.AllowWhiteSpaces, out wallTime))
                continue;
            TimeSpan offset = now.Offset;
            TimeZoneInfo zone = TimeZoneInfo.Local;
            if (zone.GetUtcOffset(now) == offset)
            {
                if (zone.IsInvalidTime(wallTime))
                    return null;
                offset = zone.IsAmbiguousTime(wallTime) ? zone.GetAmbiguousTimeOffsets(wallTime).Min() : zone.GetUtcOffset(wallTime);
            }
            try
            {
                return new DateTimeOffset(wallTime, offset).ToUniversalTime();
            }
            catch (ArgumentException)
            {
                return null;
            }
        }
        return null;
    }

    private static DateTimeOffset? ParseDuration(string value, DateTimeOffset now)
    {
        var usedUnits = new HashSet<char>();
        double seconds = 0;
        foreach (Match token in DurationToken.Matches(value))
        {
            char unit = Char.ToLowerInvariant(token.Groups["unit"].Value[0]);
            if (!usedUnits.Add(unit))
                return null;

            string amount = token.Groups["amount"].Value;
            double count;
            if (amount.Equals("a", StringComparison.OrdinalIgnoreCase) || amount.Equals("an", StringComparison.OrdinalIgnoreCase))
                count = 1;
            else if (!Double.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out count))
                return null;
            seconds += count * SecondsPerUnit[unit];
        }
        try
        {
            return now.AddSeconds(seconds).ToUniversalTime();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
