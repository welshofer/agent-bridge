import Foundation

/// The app may become active many times before WidgetKit needs a new timeline.
/// Only remember successful writes in this process. A relaunch must clear old data.
struct WidgetPublication {
    private(set) var last: BridgeSnapshot?
    private(set) var needsClear = false

    static let interval: TimeInterval = 240

    mutating func publish(_ value: BridgeSnapshot?, save: (BridgeSnapshot?) throws -> Void) rethrows -> Date? {
        if let value, let last, last.current(at: value.updatedAt) != nil,
           last.total == value.total, last.waiting == value.waiting,
           last.working == value.working, last.demo == value.demo
        {
            let next = last.updatedAt.addingTimeInterval(Self.interval)
            if value.updatedAt < next { return next }
        }

        // A failed removal must not qualify an equal count from another account for reuse.
        last = nil
        if value == nil { needsClear = true }
        try save(value)
        needsClear = false
        last = value
        return value?.updatedAt.addingTimeInterval(Self.interval)
    }
}
