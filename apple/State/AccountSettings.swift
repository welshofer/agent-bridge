import AgentBridgeAppleCore
import Foundation
#if os(macOS)
    import AppKit
#else
    import UIKit
#endif

/// Keep only the scope of the destructive choice, never a second copy of the credential.
struct SavedLoginTarget: Equatable {
    let origin: String
    private let accountID: String

    init?(origin: String?, activeID: String?, displayedID: String?, preview: Bool) {
        guard !preview, let origin, (try? RelayAddress.validated(origin).absoluteString) == origin,
              let activeID, !activeID.isEmpty, activeID == displayedID else { return nil }
        self.origin = origin
        accountID = activeID
    }

    @MainActor init?(_ store: BridgeStore) {
        self.init(origin: store.activeOrigin, activeID: store.activeAccountID,
                  displayedID: store.account?.accountId, preview: store.isFixture || store.isSample)
    }

    @MainActor func confirm(current: Self?, remove: () -> Void) {
        guard current == self else { return }
        remove()
    }
}

@MainActor
enum DeviceCodeCopy {
    #if os(macOS)
        static let options: NSPasteboard.ContentsOptions = .currentHostOnly
    #else
        static func options(at date: Date) -> [UIPasteboard.OptionsKey: Any] {
            [.localOnly: true, .expirationDate: date.addingTimeInterval(60)]
        }
    #endif

    static func copy(_ code: String) -> Bool {
        #if os(macOS)
            let board = NSPasteboard.general
            board.prepareForNewContents(with: options)
            return board.setString(code, forType: .string)
        #else
            UIPasteboard.general.setItems([["public.utf8-plain-text": code]], options: options(at: .now))
            return true
        #endif
    }
}
