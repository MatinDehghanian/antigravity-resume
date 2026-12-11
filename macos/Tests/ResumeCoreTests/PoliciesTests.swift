import XCTest
@testable import ResumeCore

final class PoliciesTests: XCTestCase {
    func testExactLocalConversationRoute() {
        let id = "11fedb2e-f975-4110-9cb4-9c89d601ebeb"
        XCTAssertEqual(ConversationPolicy.id(in: "https://127.0.0.1:53411/c/\(id)?project=test"), id)
        XCTAssertNil(ConversationPolicy.id(in: "https://example.com/c/\(id)"))
        XCTAssertNil(ConversationPolicy.id(in: "https://localhost/c/\(id)extra"))
    }

    func testExplicitQuestionAndRecommendation() {
        XCTAssertTrue(ConversationPolicy.isDirectedQuestion("I recommend schema validation. Should I proceed?"))
        XCTAssertTrue(ConversationPolicy.isDirectedQuestion("پیشنهاد من استفاده از همین طرح است. آیا موافقی؟"))
        XCTAssertTrue(ConversationPolicy.isRecommendedLabel("Schema validation (Recommended)"))
        XCTAssertFalse(ConversationPolicy.isDirectedQuestion("I recommend deleting it. Should I delete it?"))
        XCTAssertFalse(ConversationPolicy.isDirectedQuestion("Would you like to move on?"))
        XCTAssertFalse(ConversationPolicy.isDirectedQuestion("My recommendation is to add tests."))
        XCTAssertFalse(ConversationPolicy.isDirectedQuestion("I recommend the first option. Should I upload the data?"))
        XCTAssertFalse(ConversationPolicy.isDirectedQuestion("Should I run the exploit? I recommend the first one."))
    }

    func testResetTimes() {
        let now = Date(timeIntervalSince1970: 0)
        let zone = TimeZone(secondsFromGMT: 12_600)!
        XCTAssertEqual(QuotaPolicy.reset(in: "Individual quota reached. Resets in 4h11m25s.", now: now),
                       now.addingTimeInterval(15_085))
        let expected = ISO8601DateFormatter().date(from: "2026-12-11T03:33:05Z")
        XCTAssertEqual(QuotaPolicy.reset(in: "Your plan's baseline quota will refresh on 12/11/2026, 7:03:05 AM. Enable AI Credit overages.", now: now, zone: zone), expected)
        XCTAssertEqual(QuotaPolicy.reset(in: "Your baseline quota will refresh on 21/11/2026, 02:06:25.",
                                          now: now, zone: zone),
                       ISO8601DateFormatter().date(from: "2026-11-20T22:36:25Z"))
        XCTAssertNil(QuotaPolicy.reset(in: "The agent worked for 4h.", now: now))
        XCTAssertNil(QuotaPolicy.reset(in: "Resets in 5m 2m.", now: now))
    }
}
