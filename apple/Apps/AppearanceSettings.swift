import SwiftUI

struct AppearanceSettings: View {
    @AppStorage(AppAppearance.preference) private var preference = AppAppearance.system.rawValue
    @Environment(\.dynamicTypeSize) private var typeSize

    var body: some View {
        Section("Appearance") {
            let layout = typeSize.isAccessibilitySize ? AnyLayout(VStackLayout()) : AnyLayout(HStackLayout(spacing: 10))
            layout {
                ForEach(AppAppearance.allCases) { option in
                    choice(option)
                }
            }
            .buttonStyle(.plain)
            .padding(.vertical, 4)
            AccentChoices()
        }
    }

    private func choice(_ option: AppAppearance) -> some View {
        let selected = AppAppearance.saved(preference) == option
        let title: LocalizedStringKey = switch option {
        case .system: "System"
        case .light: "Light"
        case .dark: "Dark"
        }
        return Button {
            preference = option.rawValue
        } label: {
            VStack(spacing: 7) {
                HStack(spacing: 0) {
                    if option != .dark { window(dark: false) }
                    if option != .light { window(dark: true) }
                }
                .frame(height: 48)
                .clipShape(.rect(cornerRadius: 10))
                .overlay {
                    RoundedRectangle(cornerRadius: 10)
                        .strokeBorder(selected ? AnyShapeStyle(.tint) : AnyShapeStyle(Color.secondary.opacity(0.35)), lineWidth: selected ? 3 : 1)
                }
                HStack(spacing: 4) {
                    if selected { Image(systemName: "checkmark.circle.fill").foregroundStyle(.tint) }
                    Text(title)
                }.font(.subheadline.weight(selected ? .semibold : .regular))
            }
            .frame(maxWidth: .infinity)
            .contentShape(.rect)
        }
        .accessibilityLabel(Text(title))
        .accessibilityAddTraits(selected ? .isSelected : [])
        .accessibilityIdentifier("appearance." + option.rawValue)
    }

    private func window(dark: Bool) -> some View {
        ZStack {
            Rectangle().fill((dark ? Color.indigo : Color.mint).gradient)
            VStack(alignment: .leading, spacing: 4) {
                Capsule().frame(width: 12, height: 3)
                Capsule().opacity(0.4).frame(height: 3)
                Capsule().opacity(0.4).frame(height: 3)
            }
            .foregroundStyle(dark ? Color.white : .black)
            .padding(6)
            .background(dark ? Color.black.opacity(0.8) : Color.white.opacity(0.9), in: .rect(cornerRadius: 5))
            .padding(6)
        }
        .accessibilityHidden(true)
    }
}

#if os(macOS)
    @MainActor @Observable final class SettingsSelection {
        enum Pane { case connection, general, appearance, notifications }
        var pane = Pane.connection
    }

    struct DesktopSettings: View {
        @Environment(SettingsSelection.self) private var selection
        let store: BridgeStore

        var body: some View {
            @Bindable var selection = selection
            TabView(selection: $selection.pane) {
                Tab("Connection", systemImage: "network", value: .connection) {
                    ConnectionView(store: store)
                }
                Tab("General", systemImage: "gearshape", value: .general) {
                    Form {
                        SessionOrderSettings(store: store)
                        MacLoginItemView().disabled(store.isFixture)
                        AboutSettings(store: store)
                    }.formStyle(.grouped)
                }
                Tab("Appearance", systemImage: "paintpalette", value: .appearance) {
                    Form {
                        AppearanceSettings()
                        ReadingSettings()
                    }.formStyle(.grouped)
                }
                Tab("Notifications", systemImage: "bell", value: .notifications) {
                    SettingsNotificationsView(notifications: store.notifications)
                }
            }
            .frame(width: 560, height: 520)
        }
    }
#endif

struct SessionOrderSettings: View {
    @Bindable var store: BridgeStore

    var body: some View {
        Picker("Session order", selection: $store.sortOrder) {
            Text("Your order").tag("manual")
            Text("Most recent").tag("recent")
            Text("Machine").tag("machine")
        }
    }
}

struct ReadingSettings: View {
    @AppStorage("bridge.reading.showDetails") private var showDetails = true
    @AppStorage(TranscriptStyle.faceKey) private var face = TranscriptStyle.Face.system.rawValue
    @AppStorage(TranscriptStyle.spacingKey) private var extraSpacing = false

    var body: some View {
        Section("Reading") {
            Picker("Conversation font", selection: Binding(
                get: { TranscriptStyle.Face(rawValue: face) ?? .system },
                set: { face = $0.rawValue }
            )) {
                Text("System").tag(TranscriptStyle.Face.system)
                Text("Rounded").tag(TranscriptStyle.Face.rounded)
                Text("Serif").tag(TranscriptStyle.Face.serif)
            }
            .accessibilityIdentifier("reading.typeface")
            Toggle("Extra line spacing", isOn: $extraSpacing)
                .accessibilityIdentifier("reading.spacing")
            Text("The build is ready.\nYou can pick up where you left off.")
                .transcriptStyle()
                .fixedSize(horizontal: false, vertical: true)
                .padding(12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(.quaternary.opacity(0.5), in: .rect(cornerRadius: 12))
                .accessibilityLabel("Conversation preview. The build is ready. You can pick up where you left off.")
            Toggle("Show reasoning and tool history", isOn: $showDetails)
        }
    }
}

private struct TranscriptModifier: ViewModifier {
    @AppStorage(TranscriptStyle.faceKey) private var face = TranscriptStyle.Face.system.rawValue
    @AppStorage(TranscriptStyle.spacingKey) private var extraSpacing = false

    func body(content: Content) -> some View {
        let style = TranscriptStyle(savedFace: face, extraSpacing: extraSpacing)
        content.font(style.prose).lineSpacing(style.lineSpacing)
    }
}

extension View {
    func transcriptStyle() -> some View {
        modifier(TranscriptModifier())
    }
}

private struct AccentChoices: View {
    @AppStorage(AppAccent.preference) private var accent = AppAccent.system.rawValue

    var body: some View {
        let current = AppAccent.saved(accent)
        VStack(alignment: .leading, spacing: 6) {
            LabeledContent("Accent color") { Text(current.label) }
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 44, maximum: 64), spacing: 4)], spacing: 4) {
                ForEach(AppAccent.allCases) { option in
                    let selected = current == option
                    Button {
                        accent = option.rawValue
                    } label: {
                        Circle()
                            .fill(option.color.gradient)
                            .frame(width: 28, height: 28)
                            .overlay {
                                if selected {
                                    Image(systemName: "checkmark.circle.fill")
                                        .symbolRenderingMode(.palette)
                                        .foregroundStyle(.black, .white)
                                        .font(.system(size: 16, weight: .bold))
                                }
                            }
                            .padding(4)
                            .overlay {
                                if selected { Circle().strokeBorder(.primary, lineWidth: 2) }
                            }
                            .frame(width: 44, height: 44)
                            .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    .help(Text(option.label))
                    .accessibilityLabel(Text(option.label))
                    .accessibilityAddTraits(selected ? .isSelected : [])
                    .accessibilityIdentifier("accent." + option.rawValue)
                }
            }
        }
    }
}

private struct AppTheme: ViewModifier {
    @AppStorage(AppAppearance.preference) private var appearance = AppAppearance.system.rawValue
    @AppStorage(AppAccent.preference) private var accent = AppAccent.system.rawValue

    func body(content: Content) -> some View {
        content.preferredColorScheme(AppAppearance.saved(appearance).scheme)
            .tint(AppAccent.saved(accent).color)
    }
}

extension View {
    func appTheme() -> some View { modifier(AppTheme()) }
}
