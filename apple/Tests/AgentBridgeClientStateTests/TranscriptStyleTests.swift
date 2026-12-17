@testable import AgentBridgeClientState
import SwiftUI
import Testing

@Test func transcriptStyleMissingOrOldChoicesKeepSystemProseAndOriginalSpacing() {
    for raw in ["", "system", "unrecognized"] {
        let style = TranscriptStyle(savedFace: raw, extraSpacing: false)
        #expect(style.face.design == .default)
        #expect(style.lineSpacing == 4)
    }
}

@Test func transcriptStyleAdjustsSpacingIndependentlyOfTheSelectedTypeface() {
    for (raw, design) in [("rounded", Font.Design.rounded), ("serif", .serif)] {
        let normal = TranscriptStyle(savedFace: raw, extraSpacing: false)
        let relaxed = TranscriptStyle(savedFace: raw, extraSpacing: true)
        #expect(normal.face.design == design)
        #expect(relaxed.face == normal.face)
        #expect(relaxed.lineSpacing == 8)
        #expect(normal.lineSpacing == 4)
    }
    #expect(TranscriptStyle.faceKey != TranscriptStyle.spacingKey)
    #expect(TranscriptStyle.faceKey != AppAppearance.preference)
}

@Test func conversationSizeRestoresTheDefaultForOlderInstallsAndKeepsTheTypeface() {
    #expect(TranscriptStyle.Size.saved("") == .standard)
    #expect(TranscriptStyle.Size.saved("huge") == .standard)
    #expect(TranscriptStyle.sizeKey != TranscriptStyle.faceKey)
    #expect(TranscriptStyle.sizeKey != TranscriptStyle.spacingKey)
    let sizes = TranscriptStyle.Size.allCases
    #expect(sizes.map(\.factor) == [0.9, 1, 1.15, 1.3])
    for size in sizes {
        let style = TranscriptStyle(savedFace: "serif", extraSpacing: true, size: .saved(size.rawValue))
        #expect(style.face == .serif)
        #expect(style.size == size)
        #expect(style.lineSpacing == 8 * size.factor)
        #if os(macOS)
            #expect(style.prose(scaledBody: 17) == .system(size: 15 * size.factor, design: .serif))
        #else
            if size != .standard {
                #expect(style.prose(scaledBody: 28) == .system(size: 28 * size.factor, design: .serif))
            }
        #endif
    }
}
