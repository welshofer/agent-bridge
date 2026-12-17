@testable import AgentBridgeClientState
import Foundation
import Testing
#if os(macOS)
    import AppKit
#else
    import UIKit
#endif

@MainActor @Test func onlyTheSameActiveLoginCanBeRemovedAfterConfirmation() throws {
    func target(_ origin: String = "https://example.com", _ id: String = "one") -> SavedLoginTarget? {
        SavedLoginTarget(origin: origin, activeID: id, displayedID: id, preview: false)
    }
    let request = try #require(target())
    var removals = 0
    for other in [target("https://elsewhere.example"), target("https://example.com:8443"),
                  target("https://example.com", "two"), nil]
    {
        request.confirm(current: other) { removals += 1 }
    }
    #expect(removals == 0)
    request.confirm(current: target()) { removals += 1 }
    #expect(removals == 1)
}

@Test func previewsMismatchedAccountsAndInvalidOriginsCannotOfferRemoval() {
    for origin in [nil, "http://example.com", "https://example.com/?extra", "https://example.com/path"] {
        #expect(SavedLoginTarget(origin: origin, activeID: "one", displayedID: "one", preview: false) == nil)
    }
    for (id, shown, preview) in [("one", "two", false), ("one", "one", true), ("", "", false)] {
        #expect(SavedLoginTarget(origin: "https://example.com", activeID: id, displayedID: shown, preview: preview) == nil)
    }
}

@MainActor @Test func copyCodeRequestsLocalPasteboardStorageWithoutTouchingTheClipboard() {
    #if os(macOS)
        #expect(DeviceCodeCopy.options.contains(.currentHostOnly))
    #else
        let now = Date.now
        let options = DeviceCodeCopy.options(at: now)
        #expect(options[.localOnly] as? Bool == true)
        #expect(options[.expirationDate] as? Date == now.addingTimeInterval(60))
    #endif
}
