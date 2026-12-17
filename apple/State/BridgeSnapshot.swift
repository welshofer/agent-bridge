import Foundation
#if os(iOS)
    import ActivityKit

    struct BridgeActivityAttributes: ActivityAttributes {
        typealias ContentState = BridgeSnapshot
    }
#endif

/// The extension has no access to the protocol, credentials, session names or message text.
struct BridgeSnapshot: Codable, Hashable, Sendable {
    let total: Int
    let waiting: Int
    let working: Int
    let updatedAt: Date
    var demo: Bool?

    var staleDate: Date { updatedAt.addingTimeInterval(5 * 60) }

    #if os(iOS)
        private static var file: URL? {
            FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: "group.dev.agentbridge.mobile")?
                .appendingPathComponent("sessions.json")
        }

        static func read() -> Self? {
            guard let file, let data = try? Data(contentsOf: file) else { return nil }
            return try? JSONDecoder().decode(Self.self, from: data)
        }

        static func save(_ value: Self?) throws {
            guard let file else { throw CocoaError(.fileWriteNoPermission) }
            if let value {
                try JSONEncoder().encode(value).write(to: file, options: [.atomic, .completeFileProtectionUntilFirstUserAuthentication])
            } else if FileManager.default.fileExists(atPath: file.path) {
                try FileManager.default.removeItem(at: file)
            }
        }
    #endif
}

extension BridgeSnapshot {
    /// Counts are mutually exclusive. Treat an inconsistent or future-dated
    /// reading like an expired one, including after the system clock moves.
    func current(at date: Date) -> Self? {
        guard date >= updatedAt, date < staleDate, total >= 0,
              waiting >= 0, working >= 0, waiting <= total, working <= total - waiting
        else { return nil }
        return self
    }

    static let allSessionsURL = URL(string: "agentbridge://sessions")

    func waitingURL(at date: Date) -> URL? {
        guard let value = current(at: date), value.waiting > 0 else { return nil }
        return URL(string: "agentbridge://sessions/waiting")
    }
}

extension BridgeSnapshot {
    struct ActivitySummary: Equatable {
        enum Phase { case waiting, working, idle, empty }

        let phase: Phase
        let count: Int
        let detail: String

        var label: String {
            switch phase {
            case .waiting: "\(count.formatted()) waiting"
            case .working: "\(count.formatted()) working"
            case .idle: count == 1 ? "1 idle session" : "\(count.formatted()) idle sessions"
            case .empty: "No sessions"
            }
        }

        var compact: String { count > 99 ? "99+" : String(count) }
    }

    func activitySummary(at date: Date) -> ActivitySummary? {
        guard current(at: date) != nil else { return nil }
        if waiting > 0 {
            return ActivitySummary(phase: .waiting, count: waiting, detail: "\(working.formatted()) working · \(total.formatted()) total")
        }
        if working > 0 {
            return ActivitySummary(phase: .working, count: working, detail: "0 waiting · \(total.formatted()) total")
        }
        if total == 0 { return ActivitySummary(phase: .empty, count: 0, detail: "") }
        return ActivitySummary(phase: .idle, count: total, detail: "0 waiting · 0 working")
    }
}

extension BridgeSnapshot {
    struct Mix: Equatable {
        let waitingEnd: Double
        let workingEnd: Double
        let idle: Int
        let description: String
    }

    func mix(at date: Date) -> Mix? {
        guard current(at: date) != nil, total > 0 else { return nil }
        // Validation before adding protects against overflow in a malformed shared file.
        let active = waiting + working
        let idle = total - active
        return Mix(waitingEnd: Double(waiting) / Double(total), workingEnd: Double(active) / Double(total),
                   idle: idle, description: "\(waiting) waiting, \(working) working, \(idle) idle, \(total) total")
    }
}
