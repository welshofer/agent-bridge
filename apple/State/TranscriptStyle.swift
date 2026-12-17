import SwiftUI

struct TranscriptStyle {
    enum Face: String, CaseIterable {
        case system, rounded, serif

        var design: Font.Design {
            switch self {
            case .system: .default
            case .rounded: .rounded
            case .serif: .serif
            }
        }
    }

    enum Size: String, CaseIterable {
        case compact, standard, large, extraLarge

        var factor: CGFloat {
            switch self {
            case .compact: 0.9
            case .standard: 1
            case .large: 1.15
            case .extraLarge: 1.3
            }
        }

        var title: LocalizedStringKey {
            switch self {
            case .compact: "Compact"
            case .standard: "Standard"
            case .large: "Large"
            case .extraLarge: "Extra Large"
            }
        }

        static func saved(_ value: String) -> Self { Self(rawValue: value) ?? .standard }
    }

    static let sizeKey = "bridge.reading.size"
    static let faceKey = "bridge.reading.typeface"
    static let spacingKey = "bridge.reading.extraSpacing"
    let face: Face
    let size: Size
    let lineSpacing: CGFloat

    init(savedFace: String, extraSpacing: Bool, size: Size = .standard) {
        self.size = size
        face = Face(rawValue: savedFace) ?? .system
        lineSpacing = (extraSpacing ? 8 : 4) * size.factor
    }

    func prose(scaledBody: CGFloat) -> Font {
        #if os(macOS)
            .system(size: 15 * size.factor, design: face.design)
        #else
            // Use the semantic body font unchanged for the default selection.
            if size == .standard { return .system(.body, design: face.design) }
            return .system(size: scaledBody * size.factor, design: face.design)
        #endif
    }
}
