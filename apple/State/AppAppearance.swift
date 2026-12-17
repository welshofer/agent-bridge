import SwiftUI

enum AppAppearance: String, CaseIterable, Identifiable {
    case system, light, dark

    static let preference = "bridge.appearance"
    var id: String { rawValue }

    static func saved(_ value: String) -> Self {
        Self(rawValue: value) ?? .system
    }

    var scheme: ColorScheme? {
        switch self {
        case .system: nil
        case .light: .light
        case .dark: .dark
        }
    }
}

enum AppAccent: String, CaseIterable, Identifiable {
    case system, indigo, purple, pink, teal

    static let preference = "bridge.appearance.accent"
    var id: String { rawValue }

    static func saved(_ value: String) -> Self {
        Self(rawValue: value) ?? .system
    }

    var color: Color {
        switch self {
        case .system: .accentColor
        case .indigo: .indigo
        case .purple: .purple
        case .pink: .pink
        case .teal: .teal
        }
    }

    var label: LocalizedStringKey {
        switch self {
        case .system: "System"
        case .indigo: "Indigo"
        case .purple: "Purple"
        case .pink: "Pink"
        case .teal: "Teal"
        }
    }
}
