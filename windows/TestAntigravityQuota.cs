using System;
using System.Globalization;
using System.Threading;

internal static class TestAntigravityQuota
{
    private static readonly TimeSpan Offset = TimeSpan.FromMinutes(210);
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 11, 2, 51, 40, Offset);

    public static void Main()
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        Expect("Error Individual quota reached. Please upgrade your subscription to increase your limits. Resets in 4h11m25s.",
            Now.AddHours(4).AddMinutes(11).AddSeconds(25));
        Expect("Your plan's baseline quota will refresh on 12/11/2026, 7:03:05 AM. To continue using this model now, enable AI Credit overages.",
            new DateTimeOffset(2026, 12, 11, 7, 3, 5, Offset));
        Expect("Model quota limit exceeded. You can resume using this model at 12/11/2026,7:03:05 AM.",
            new DateTimeOffset(2026, 12, 11, 7, 3, 5, Offset));
        Expect("Refreshes in 6 days and 18 hours.", Now.AddDays(6).AddHours(18));
        Expect("Resets in 5d23h.", Now.AddDays(5).AddHours(23));
        Expect("Refreshes in 2 hours, 30 min.", Now.AddHours(2).AddMinutes(30));
        Expect("Resets in 1.5h.", Now.AddMinutes(90));
        Expect("Rate limit reached. Try again in a minute.", Now.AddMinutes(1));
        Expect("Quota exceeded. Please wait an hour.", Now.AddHours(1));
        Expect("Quota reached. Retry in 0s.", Now);
        Expect("Your quota resets at 2026-12-11T07:03:05+03:30.",
            new DateTimeOffset(2026, 12, 11, 7, 3, 5, Offset));
        Expect("Your quota resets on Dec 11, 2026 at 3:33:05 UTC.",
            new DateTimeOffset(2026, 12, 11, 3, 33, 5, TimeSpan.Zero));
        Expect("Resets in 4h11m. Resets in 4h11m. Quota will refresh on 12/11/2026, 7:03:05 AM.",
            new DateTimeOffset(2026, 12, 11, 7, 3, 5, Offset));
        Expect("Quota will refresh on 12/13/2026, 7:03:05 AM.",
            new DateTimeOffset(2026, 12, 13, 7, 3, 5, Offset));
        Expect("Quota will refresh on 13/12/2026, 07:03:05.",
            new DateTimeOffset(2026, 12, 13, 7, 3, 5, Offset));
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        Expect("Quota will refresh on 12/11/2026, 07:03:05.",
            new DateTimeOffset(2026, 11, 12, 7, 3, 5, Offset));
        Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        Expect(null, null);
        Expect("Please try again in 1 hour.", null);
        Expect("The model ran for 3 hours.", null);
        Expect("The quota limit was reached.", null);
        Expect("Resets in -5h.", null);
        Expect("Resets in 2h30.", null);
        Expect("Resets in 2h -30m.", null);
        Expect("Resets in 2h and 30.", null);
        Expect("Resets in 2h30q.", null);
        Expect("Resets in 3h 1 hour.", null);
        Expect("Resets in 2000000000000000000w", null);
        Expect("Your quota resets on 12/11/2026.", null);
        Expect("Your quota resets on 12/11/2026, 7:03:80 AM.", null);
        Expect("Your quota resets on 02/30/2026, 7:03 AM.", null);
        Expect("Your quota resets on 12/11/2026, 7:03:05 AM. Resets in 5h.", null);
        Expect("Model A resets in 4h. Model B resets in 5h.", null);
        Console.WriteLine("Passed 30 Antigravity quota parsing checks.");
    }

    private static void Expect(string text, DateTimeOffset? expected)
    {
        DateTimeOffset? result = QuotaParser.GetResetUtc(text, Now);
        if (result != expected || (result.HasValue && result.Value.Offset != TimeSpan.Zero))
            throw new InvalidOperationException(String.Format("Expected {0:O}, got {1:O} for: {2}", expected, result, text));
    }
}
