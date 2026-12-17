@testable import AgentBridgeClientState
import Foundation
import Testing
import UserNotifications

@Test func silentNotificationsStillShowBannersAndQuestionsCanSoundOnTheirOwn() {
    for policy in NotificationSound.allCases {
        let content = UNMutableNotificationContent()
        content.body = "Example"
        for kind in [BridgeSessionNotice.Kind.question, .finished] {
            let audible = policy == .all || (policy == .questions && kind == .question)
            policy.apply(to: content, kind: kind)
            #expect((content.sound != nil) == audible)
            #expect(content.body == "Example")
            let options = policy.presentation(for: kind)
            #expect(options.contains(.sound) == audible)
            #expect(options.contains([.banner, .list]))
        }
    }
}

@Test func soundSelectionRestoresWithoutChangingQuietModeOrOptingIn() throws {
    let name = "sound-test-" + UUID().uuidString
    let defaults = try #require(UserDefaults(suiteName: name))
    defer { defaults.removePersistentDomain(forName: name) }
    #expect(NotificationSound(defaults: defaults) == .all)
    defaults.set("unknown", forKey: NotificationSound.preference)
    #expect(NotificationSound(defaults: defaults) == .all)
    defaults.set(true, forKey: "bridge.notifications.quiet")
    for policy in NotificationSound.allCases {
        defaults.set(policy.rawValue, forKey: NotificationSound.preference)
        #expect(NotificationSound(defaults: defaults) == policy)
        #expect(defaults.bool(forKey: "bridge.notifications.quiet"))
        #expect(!defaults.bool(forKey: "bridge.notifications.enabled"))
    }
}
