@testable import AgentBridgeClientState
import Foundation
import Testing

private let start = Date(timeIntervalSinceReferenceDate: 1000)

private func reading(_ seconds: Double, waiting: Int = 1, working: Int = 2, total: Int = 4, demo: Bool? = nil) -> BridgeSnapshot {
    BridgeSnapshot(total: total, waiting: waiting, working: working, updatedAt: start.addingTimeInterval(seconds), demo: demo)
}

@Test func repeatedForegroundEntriesShareOneWriteAndKeepTheOriginalDeadline() {
    var widget = WidgetPublication()
    var writes = 0
    for offset in 0 ..< 240 {
        let next = widget.publish(reading(Double(offset))) { _ in writes += 1 }
        #expect(next == start.addingTimeInterval(240))
    }
    #expect(writes == 1)
    #expect(widget.last?.updatedAt == start)
    let next = widget.publish(reading(240)) { _ in writes += 1 }
    #expect(next == start.addingTimeInterval(480))
    #expect(writes == 2)
}

@Test func everyChangePurgeAndClockReversalPublishesImmediately() {
    var widget = WidgetPublication()
    var saved: [BridgeSnapshot?] = []
    let updates: [BridgeSnapshot?] = [
        reading(0), reading(1, waiting: 2), reading(2, waiting: 2, working: 1),
        reading(3, waiting: 2, working: 1, total: 5), reading(4, demo: true),
        reading(5), reading(4), nil, reading(6), reading(320),
    ]
    for value in updates {
        _ = widget.publish(value) { saved.append($0) }
        #expect(widget.last == value)
    }
    #expect(saved == updates)
}

@Test func aFailedClearOrSaveNeverSuppressesTheNextWrite() {
    enum Failure: Error { case unavailable }
    var widget = WidgetPublication()
    _ = widget.publish(reading(0)) { _ in }
    for value in [nil, reading(1, waiting: 2)] {
        do {
            _ = try widget.publish(value) { _ in throw Failure.unavailable }
            Issue.record("The failed write should reach the caller")
        } catch {}
        #expect(widget.last == nil)
        var retried = false
        _ = widget.publish(reading(2)) { _ in retried = true }
        #expect(retried)
    }
}

@Test func failedPurgesRemainDueEvenWhenNoMoreSessionsArrive() {
    enum Failure: Error { case locked }
    var widget = WidgetPublication()
    _ = widget.publish(reading(0)) { _ in }
    do {
        _ = try widget.publish(nil) { _ in throw Failure.locked }
        Issue.record("A locked container must fail the clear")
    } catch {}
    #expect(widget.needsClear)
    #expect(widget.last == nil)
    var cleared = false
    if widget.needsClear {
        _ = widget.publish(nil) { value in cleared = value == nil }
    }
    #expect(cleared)
    #expect(!widget.needsClear)
    #expect(widget.last == nil)
}
