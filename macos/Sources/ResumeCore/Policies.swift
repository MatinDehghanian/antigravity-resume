import CryptoKit
import Foundation

public enum ConversationPolicy {
    public static let recommendedReply = "Please use the option you recommended and continue with the current task. Ask me before any destructive action, change to permissions, external transmission, or other action requiring explicit approval."
    private static let route = try! NSRegularExpression(
        pattern: #"^https?://(?:127\.0\.0\.1|localhost)(?::\d+)?/c/([a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})(?:[/?#]|$)"#,
        options: .caseInsensitive)
    private static let sensitive = #"\b(?:permission|sandbox|privilege|destructive|irreversible|sudo|administrator|force[ -]?push|delete|wipe|erase|drop (?:the |a )?(?:db|database|table)|overwrite|credential|password|secret|pay(?:ment)?|purchase|credit card|publish|upload|deploy|send (?:an? |the )?(?:email|message)|share (?:the |a )?(?:file|data|link)|exploit|payload|vulnerability reproduction|offensive|bypass)\b|مجوز|دسترسی(?: مدیریتی)?|رمز عبور|پرداخت|خرید|حذف|پاک کردن|انتشار|آپلود|ارسال (?:ایمیل|پیام|فایل)|دور زدن"#

    public static func id(in url: String) -> String? {
        guard let match = route.firstMatch(in: url, range: NSRange(url.startIndex..., in: url)),
              let range = Range(match.range(at: 1), in: url) else { return nil }
        return url[range].lowercased()
    }

    public static func containsSensitiveAction(_ text: String) -> Bool {
        matches(text, sensitive)
    }

    public static func isRecommendedLabel(_ text: String) -> Bool {
        matches(text, #"(?:\(\s*recommended\s*\)|\b(?:recommended|پیشنهادی)\s*[:：]|\bپیشنهادی\s*\))"#)
    }

    public static func isDirectedQuestion(_ response: String) -> Bool {
        guard isQuestion(response), !containsSensitiveAction(response) else { return false }
        let tail = String(response.suffix(1600)).trimmingCharacters(in: .whitespacesAndNewlines)
        return matches(tail, #"\b(?:i (?:would )?(?:recommend|suggest|propose|prefer)|my recommendation|recommended (?:option|approach)|my suggestion)\b|پیشنهاد(?:م| من| می.کنم)|گزینه.?ی پیشنهادی"#)
    }

    public static func isQuestion(_ response: String) -> Bool {
        let tail = String(response.suffix(1600)).trimmingCharacters(in: .whitespacesAndNewlines)
        guard tail.hasSuffix("?") || tail.hasSuffix("؟") else { return false }
        return matches(String(tail.suffix(380)), #"\b(?:should i|shall i|would you (?:like|prefer)|do you (?:want|prefer|agree)|what (?:would you|do you)|which (?:option|approach|would you|do you)|is that (?:okay|ok)|does that work)\b|آیا|مایل(?:ید| هستید)|می.خواه(?:ی|ید)|می.خوای|ترجیح می.د(?:ی|ید)|موافق(?:ی|ید)|کدام گزینه"#)
    }

    public static func key(_ value: String) -> String {
        SHA256.hash(data: Data(value.utf8)).map { String(format: "%02x", $0) }.joined()
    }

    private static func matches(_ text: String, _ pattern: String) -> Bool {
        text.range(of: pattern, options: [.regularExpression, .caseInsensitive]) != nil
    }
}

public enum QuotaPolicy {
    private static let timestamp = #"\b(?:resets?|refresh(?:es)?|renew(?:s)?|resume using this model)\s+(?:on|at|after|by)\s+((?:\d{4}-\d{2}-\d{2}|\d{1,2}[/.-]\d{1,2}[/.-]\d{4})[T, ]+\s*\d{1,2}:\d{2}(?::\d{2})?(?:\s*[AP]M)?(?:\s*(?:Z|UTC|GMT|[+-]\d{2}:?\d{2}))?)(?![\d:a-z])"#
    private static let duration = #"\b(?:resets?|refresh(?:es)?|renew(?:s)?|resume using this model)\s+in\s+((?:\d+(?:\.\d+)?\s*(?:weeks?|days?|hours?|hrs?|minutes?|mins?|seconds?|secs?|[wdhms])(?![a-z])(?:[ ,]+(?:and\s+)?)?)+)"#
    private static let unit = #"(\d+(?:\.\d+)?)\s*([wdhms])[a-z]*"#

    public static func isQuotaError(_ text: String) -> Bool {
        text.range(of: #"individual quota reached|model quota|baseline quota|quota (?:has been )?(?:reached|exceeded|limit|exhausted)|resource exhausted|usage limit|rate limit"#,
                   options: [.regularExpression, .caseInsensitive]) != nil
    }

    public static func reset(in text: String?, now: Date, zone: TimeZone = .current) -> Date? {
        guard let text, !text.isEmpty else { return nil }
        let absolute = Set(captures(timestamp, in: text).compactMap { values in parseDate(values[0], zone: zone) })
        let relative = Set(captures(duration, in: text).compactMap { values -> Date? in
            let parts = captures(unit, in: values[0])
            let seconds = ["w": 604800.0, "d": 86400.0, "h": 3600.0, "m": 60.0, "s": 1.0]
            var used = Set<String>()
            var total = 0.0
            for part in parts {
                let key = part[1].lowercased()
                guard used.insert(key).inserted, let amount = Double(part[0]), let scale = seconds[key] else { return nil }
                total += amount * scale
            }
            return !parts.isEmpty && total.isFinite ? now.addingTimeInterval(total) : nil
        })
        guard absolute.count <= 1, relative.count <= 1 else { return nil }
        if let date = absolute.first, let computed = relative.first, abs(date.timeIntervalSince(computed)) > 120 {
            return nil
        }
        return absolute.first ?? relative.first
    }

    private static func parseDate(_ text: String, zone: TimeZone) -> Date? {
        let cleaned = text.replacingOccurrences(of: #"\s*(?:UTC|GMT)$"#, with: " Z",
                                                options: [.regularExpression, .caseInsensitive])
            .replacingOccurrences(of: #"\s*,\s*"#, with: " ", options: .regularExpression)
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = zone
        formatter.isLenient = false
        let dates = ["yyyy-MM-dd'T'", "yyyy-MM-dd ", "M/d/yyyy ", "d/M/yyyy ", "M.d.yyyy ", "d.M.yyyy "]
        let times = ["h:mm:ss a", "h:mm a", "HH:mm:ss", "HH:mm"]
        let zones = ["XXXXX", " XXXXX", "Z", " Z", ""]
        for date in dates {
            for time in times {
                for suffix in zones {
                    formatter.dateFormat = date + time + suffix
                    if let result = formatter.date(from: cleaned) { return result }
                }
            }
        }
        return nil
    }

    private static func captures(_ pattern: String, in text: String) -> [[String]] {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive) else { return [] }
        return regex.matches(in: text, range: NSRange(text.startIndex..., in: text)).map { match in
            (1..<match.numberOfRanges).compactMap { index in
                Range(match.range(at: index), in: text).map { String(text[$0]) }
            }
        }
    }
}
