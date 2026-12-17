@testable import AgentBridgeClientState
import Foundation
import Testing

@Test func widgetDestinationsOpenOnlyTheCorrespondingList() throws {
    let now = Date.now
    let snapshot = BridgeSnapshot(total: 5, waiting: 2, working: 3, updatedAt: now)
    #expect(try SessionDestination(url: #require(BridgeSnapshot.allSessionsURL)) == .all)
    #expect(try SessionDestination(url: #require(snapshot.waitingURL(at: now))) == .waiting)
    #expect(snapshot.waitingURL(at: snapshot.staleDate) == nil)
    #expect(snapshot.waitingURL(at: now.addingTimeInterval(-1)) == nil)
    #expect(BridgeSnapshot(total: 1, waiting: 0, working: 1, updatedAt: now).waitingURL(at: now) == nil)
}

@Test func widgetRejectsInconsistentCountsBeforeRenderingLinksOrTotals() {
    for (total, waiting, working) in [(2, 3, 0), (1, -1, 0), (0, 0, -1), (Int.max, 2, Int.max), (-1, 0, 1)] {
        let snapshot = BridgeSnapshot(total: total, waiting: waiting, working: working, updatedAt: .now)
        #expect(snapshot.current(at: .now) == nil)
        #expect(snapshot.waitingURL(at: .now) == nil)
    }
}

@Test func activitySummaryPrioritizesQuestionsThenWorkingSessionsBeforeIdleTotals() {
    let now = Date.now
    func reading(_ waiting: Int, _ working: Int) -> BridgeSnapshot.ActivitySummary? {
        BridgeSnapshot(total: 8, waiting: waiting, working: working, updatedAt: now).activitySummary(at: now)
    }
    #expect(reading(1, 2)?.label == "1 waiting")
    #expect(reading(0, 2)?.compact == "2")
    #expect(reading(0, 2)?.label == "2 working")
    #expect(reading(0, 0)?.label == "8 idle sessions")
}

@Test func activitySummaryKeepsFullAccessibleCountsAndDropsExpiredReadings() {
    let value = BridgeSnapshot(total: 130, waiting: 110, working: 1, updatedAt: .now)
    #expect(value.activitySummary(at: value.updatedAt)?.compact == "99+")
    #expect(value.activitySummary(at: value.updatedAt)?.label == "110 waiting")
    #expect(value.activitySummary(at: value.staleDate) == nil)
}

@Test func theRingShowsMutuallyExclusiveSharesWithExactAccessibleTotals() throws {
    let date = Date.now
    let value = BridgeSnapshot(total: 8, waiting: 2, working: 5, updatedAt: date)
    let mix = try #require(value.mix(at: date))
    #expect(mix.waitingEnd == 0.25)
    #expect(mix.workingEnd == 0.875)
    #expect(mix.idle == 1)
    #expect(mix.description == "2 waiting, 5 working, 1 idle, 8 total")
    #expect(value.mix(at: value.staleDate) == nil)
    #expect(value.mix(at: date.addingTimeInterval(-1)) == nil)
}

@Test func theRingHandlesIdleEmptyAndOverflowWithoutInventingProgress() {
    let date = Date.now
    func mix(_ total: Int, _ waiting: Int, _ working: Int) -> BridgeSnapshot.Mix? {
        BridgeSnapshot(total: total, waiting: waiting, working: working, updatedAt: date).mix(at: date)
    }
    #expect(mix(0, 0, 0) == nil)
    #expect(mix(8, 0, 0)?.idle == 8)
    #expect(mix(8, 0, 8)?.workingEnd == 1)
    #expect(mix(Int.max, 1, Int.max) == nil)
    #expect(mix(Int.max, Int.max, 0)?.waitingEnd == 1)
}

@Test func activityDetailsExplainTheLeadingCountWithoutRepeatingIt() throws {
    let date = Date.now
    func reading(_ waiting: Int, _ working: Int) throws -> BridgeSnapshot.ActivitySummary {
        try #require(BridgeSnapshot(total: 7, waiting: waiting, working: working, updatedAt: date).activitySummary(at: date))
    }
    let question = try reading(1, 4)
    #expect(question.phase == .waiting)
    #expect(question.detail == "4 working · 7 total")
    let working = try reading(0, 3)
    #expect(working.phase == .working)
    #expect(working.detail == "0 waiting · 7 total")
    let idle = try reading(0, 0)
    #expect(idle.phase == .idle)
    #expect(idle.label == "7 idle sessions")
    #expect(idle.detail == "0 waiting · 0 working")
}

@Test func anEmptyActivityDiffersFromAStaleOrInvalidReading() {
    let now = Date.now
    let empty = BridgeSnapshot(total: 0, waiting: 0, working: 0, updatedAt: now)
    #expect(empty.activitySummary(at: now)?.phase == .empty)
    #expect(empty.activitySummary(at: now)?.label == "No sessions")
    #expect(empty.activitySummary(at: empty.staleDate) == nil)
    #expect(BridgeSnapshot(total: 1, waiting: 2, working: 0, updatedAt: now).activitySummary(at: now) == nil)
}
