import SwiftUI
#if os(macOS)
    import AppKit
#else
    import UIKit
#endif

struct ConnectionView: View {
    @Bindable var store: BridgeStore
    @Environment(\.dismiss) private var dismiss
    #if os(iOS)
        @Environment(SessionGlances.self) private var glances
        @State private var path: [Pane] = []

        private enum Pane: String, Hashable {
            case connection, general, appearance, notifications, widgets
        }
    #endif
    @State private var relayAddress: String
    @State private var deviceName: String
    @State private var profile: String
    @State private var copiedCode = false
    @State private var signOutTarget: SavedLoginTarget?

    init(store: BridgeStore, openConnection: Bool = false) {
        #if os(iOS)
            _path = State(initialValue: openConnection ? [.connection] : [])
        #endif
        self.store = store
        _relayAddress = State(initialValue: store.relayAddress)
        _deviceName = State(initialValue: store.deviceName)
        _profile = State(initialValue: store.profile)
    }

    var body: some View {
        #if os(macOS)
            connection
        #else
            NavigationStack(path: $path) {
                List {
                    Section {
                        NavigationLink(value: Pane.connection) {
                            Label {
                                VStack(alignment: .leading, spacing: 4) {
                                    Text("Connection").font(.headline)
                                    Text(store.connectionStatus).font(.subheadline).foregroundStyle(.secondary)
                                }.padding(.vertical, 4)
                            } icon: {
                                Image(systemName: "network").font(.title2)
                            }
                        }
                        .accessibilityIdentifier("settings.connection")
                    }
                    Section {
                        row(.general, "General", "gearshape.fill", .gray)
                        row(.appearance, "Appearance", "paintpalette.fill", .indigo)
                        row(.notifications, "Notifications", "bell.fill", .red)
                        row(.widgets, "Widgets & Live Activities", "square.grid.2x2.fill", .teal)
                    }
                }
                .navigationTitle("Settings")
                .toolbar { done }
                .navigationDestination(for: Pane.self) { pane in
                    destination(pane)
                        .navigationBarTitleDisplayMode(.inline)
                        .toolbar { done }
                }
            }
            .appTheme()
        #endif
    }

    #if os(iOS)
        private func row(_ pane: Pane, _ title: LocalizedStringKey, _ symbol: String, _ color: Color) -> some View {
            NavigationLink(value: pane) {
                Label {
                    Text(title)
                } icon: {
                    Image(systemName: symbol).font(.body.weight(.medium))
                        .foregroundStyle(.white)
                        .frame(width: 30, height: 30)
                        .background(color.gradient, in: .rect(cornerRadius: 7))
                }
            }
            .accessibilityIdentifier("settings." + pane.rawValue)
        }

        private var done: some ToolbarContent {
            ToolbarItem(placement: .confirmationAction) {
                Button("Done") { dismiss() }
            }
        }

        @ViewBuilder private func destination(_ pane: Pane) -> some View {
            switch pane {
            case .connection:
                connection.navigationTitle("Connection")
            case .general:
                Form {
                    Section { SessionOrderSettings(store: store) }
                    AboutSettings(store: store, close: { dismiss() })
                }.navigationTitle("General")
            case .appearance:
                Form {
                    AppearanceSettings()
                    ReadingSettings()
                }.navigationTitle("Appearance")
            case .notifications:
                SettingsNotificationsView(notifications: store.notifications)
            case .widgets:
                let feed = SessionFeed(store)
                Form {
                    Section {
                        if let counts = feed.counts {
                            LabeledContent {
                                Text(counts.waiting, format: .number).monospacedDigit()
                            } label: {
                                Label("Waiting", systemImage: "questionmark.bubble.fill")
                            }
                            LabeledContent {
                                Text(counts.working, format: .number).monospacedDigit()
                            } label: {
                                Label("Working", systemImage: "waveform")
                            }
                            LabeledContent("All sessions", value: counts.total, format: .number)
                        } else {
                            Text("Connect to see current session counts.").foregroundStyle(.secondary)
                        }
                        if let update = glances.lastWidgetUpdate(for: feed) {
                            LabeledContent("Last saved") {
                                Text(update, style: .relative).monospacedDigit()
                            }
                            .accessibilityIdentifier("widgets.lastSaved")
                        }
                    } header: {
                        Text(feed.scope == .demo ? "Demo sessions" : "Widget data")
                    } footer: {
                        Text("Only counts and the update time are shared. Home Screen updates can take longer to appear. Readings expire after five minutes.")
                    }
                    Section {
                        Button(glances.following ? "End Live Activity" : "Start Live Activity", systemImage: "waveform.circle") {
                            dismiss()
                            Task { await glances.toggle(feed) }
                        }
                        .disabled(!glances.following && (feed.counts?.total ?? 0) == 0)
                        Text("Add Slipgates from the widget gallery on your Home Screen or Lock Screen. Tap the widget to open waiting questions or see all sessions.")
                    } header: {
                        Text("Live Activity")
                    } footer: {
                        Text("Counts refresh while Slipgates is open. Start a Live Activity when sessions are connected.")
                    }
                }.navigationTitle("Widgets & Live Activities")
            }
        }
    #endif

    private var connection: some View {
        Form {
            Section("Connection") {
                Text(store.connectionStatus)
                if !store.isSample {
                    Text(store.remoteStatus).font(.caption).foregroundStyle(.secondary)
                }
                if let cacheStatus = store.cacheStatus {
                    Text(cacheStatus).font(.caption).foregroundStyle(.secondary)
                }
                Button("Reconnect", action: connect).disabled(store.isSigningIn || store.isFixture)
                if store.isLive || store.isConnecting {
                    Button("Disconnect", action: store.disconnect).disabled(store.isFixture)
                }
            }
            Section {
                if let account = store.account {
                    Label(account.login, systemImage: "person.crop.circle")
                    Button("Sign Out…", role: .destructive) {
                        signOutTarget = SavedLoginTarget(store)
                    }
                    .disabled(SavedLoginTarget(store) == nil)
                    .confirmationDialog("Remove the saved login from this device?", isPresented: Binding(
                        get: { signOutTarget != nil },
                        set: { if !$0 { signOutTarget = nil } }
                    ), titleVisibility: .visible, presenting: signOutTarget) { target in
                        Button("Sign Out", role: .destructive) {
                            target.confirm(current: SavedLoginTarget(store), remove: store.signOut)
                        }
                        Button("Cancel", role: .cancel) {}
                    } message: { target in
                        Text("This removes the Keychain login for \(target.origin) and clears saved usage for this account. The device key stays in Keychain. To keep the login, choose Disconnect instead.")
                    }
                } else if store.isSigningIn {
                    if let code = store.signInCode {
                        Text(code.userCode).font(.title2.monospaced()).textSelection(.enabled).privacySensitive()
                        Button(copiedCode ? "Code Copied" : "Copy Code", systemImage: "doc.on.doc") {
                            copiedCode = DeviceCodeCopy.copy(code.userCode)
                        }
                        .task(id: copiedCode) {
                            guard copiedCode else { return }
                            do { try await Task.sleep(for: .seconds(3)) } catch { return }
                            copiedCode = false
                        }
                        .onDisappear { copiedCode = false }
                        Link("Continue on GitHub", destination: code.verificationUri)
                    } else {
                        ProgressView("Requesting sign-in code…")
                    }
                    Button("Cancel Sign In", role: .cancel, action: store.cancelSignIn)
                } else {
                    Button("Sign In with GitHub") {
                        applySettings()
                        copiedCode = false
                        store.signIn()
                    }
                }
                if let status = store.signInStatus {
                    Text(status).font(.callout).foregroundStyle(.secondary)
                }
            } header: {
                Text("GitHub account")
            } footer: {
                Label("Your login and device key stay in Keychain on this device. Disconnect keeps the saved login.", systemImage: "key.fill")
            }
            .disabled(store.isFixture)
            .onChange(of: SavedLoginTarget(store)) { signOutTarget = nil }
            .onDisappear { signOutTarget = nil }
            Section {
                TextField("Relay address", text: $relayAddress)
                    .autocorrectionDisabled()
                #if os(iOS)
                    .textInputAutocapitalization(.never)
                    .keyboardType(.URL)
                #endif
                TextField("This device’s name", text: $deviceName)
                #if os(macOS)
                    TextField("Local host profile", text: $profile).autocorrectionDisabled()
                #endif
                Button("Apply and Reconnect", action: connect).accessibilityIdentifier("settings.apply")
            } header: {
                Text("Relay & Device")
            } footer: {
                Text("Sign in with the same GitHub account as your hosts to connect your machines.")
            }
            .disabled(store.isSigningIn || store.isFixture)
        }
        .formStyle(.grouped)
    }

    private func applySettings() {
        store.relayAddress = relayAddress.trimmingCharacters(in: .whitespacesAndNewlines)
        store.deviceName = deviceName.trimmingCharacters(in: .whitespacesAndNewlines)
        store.profile = profile.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func connect() {
        applySettings()
        store.connect()
    }
}

struct AboutSettings: View {
    let store: BridgeStore
    var close: (() -> Void)?
    @Environment(\.dismiss) private var dismiss
    var body: some View {
        Section("About Slipgates") {
            if let privacy = URL(string: "https://slipgates.com/privacy") {
                Link("Slipgates Privacy Notice", destination: privacy)
            }
            if let version = bundleValue("CFBundleShortVersionString") {
                LabeledContent("Version", value: version)
            }
            if let build = bundleValue("CFBundleVersion") {
                LabeledContent("Build", value: build)
            }
            #if DEBUG
                Text("Development build").font(.caption).foregroundStyle(.secondary)
            #else
                if bundleValue("CFBundleShortVersionString") == nil, bundleValue("CFBundleVersion") == nil {
                    Text("Version information is unavailable.").foregroundStyle(.secondary)
                }
            #endif
        }
        Section("Preview") {
            Button(store.isSample ? "Close Sample Sessions" : "Explore Sample Sessions") {
                store.cancelSignIn()
                if store.isSample {
                    store.closeSamples()
                } else {
                    store.showSamples()
                }
                if let close { close() } else { dismiss() }
            }
        }.disabled(store.isFixture)
    }

    private func bundleValue(_ key: String) -> String? {
        guard let value = Bundle.main.object(forInfoDictionaryKey: key) as? String, !value.isEmpty else { return nil }
        return value
    }
}
