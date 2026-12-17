@testable import AgentBridgeClientState
import SwiftUI
import Testing

@Test func appearanceDefaultsToTheSystemIfMissingOrUnknown() {
    for value in ["", "automatic", "unknown", "system"] {
        #expect(AppAppearance.saved(value).scheme == nil)
    }
}

@Test func appearanceChoicesRoundTripWithoutChangingDeviceSettings() {
    #expect(AppAppearance.saved("light").scheme == .light)
    #expect(AppAppearance.saved("dark").scheme == .dark)
    for choice in AppAppearance.allCases {
        #expect(AppAppearance.saved(choice.rawValue) == choice)
    }
}

@Test func accentChoicesAreIndependentOfTheColorSchemeAndRecoverUnknownValues() {
    #expect(AppAccent.preference != AppAppearance.preference)
    #expect(AppAccent.saved("dark") == .system)
    #expect(AppAccent.saved("").color == .accentColor)
    #expect(AppAccent.saved("indigo").color == .indigo)
    #expect(AppAccent.saved("teal").color == .teal)
    for choice in AppAccent.allCases {
        #expect(AppAccent.saved(choice.rawValue) == choice)
    }
}
