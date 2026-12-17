import SwiftUI

struct SettingsNotificationsView: View {
    @Bindable var notifications: BridgeNotificationManager
    @Environment(\.scenePhase) private var phase

    var body: some View {
        Form {
            Section {
                Toggle("Enable notifications", isOn: Binding(get: { notifications.enabled }, set: { value in
                    Task { await notifications.setEnabled(value) }
                }))
                .disabled(notifications.isRequestingPermission)
                Text(notifications.status)
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                #if os(iOS)
                    if let url = URL(string: UIApplication.openNotificationSettingsURLString) {
                        Link("Open Notification Settings", destination: url)
                    }
                #endif
            } header: {
                Text("Notifications")
            } footer: {
                #if os(iOS)
                    Text("Notifications are available while Slipgates is open. Background push notifications are not configured.")
                #else
                    Text("The Dock badge counts sessions waiting for an answer while the app is running.")
                #endif
            }
            Section {
                Toggle("Quiet mode", isOn: $notifications.quiet)
                    .disabled(!notifications.enabled)
                Toggle("Notify when a turn finishes", isOn: $notifications.notifyFinished)
                    .disabled(!notifications.enabled)
                Picker("Play sounds", selection: $notifications.sound) {
                    Text("All Alerts").tag(NotificationSound.all)
                    Text("Questions Only").tag(NotificationSound.questions)
                    Text("Silent").tag(NotificationSound.silent)
                }
                .accessibilityIdentifier("notifications.sound")
            } header: {
                Text("Alerts")
            } footer: {
                Text("Silent keeps banners visible. Quiet mode pauses both banners and sounds. Focus and system settings still apply.")
            }
            Section {
                Toggle("Show session and question previews", isOn: $notifications.showPreviews)
                    .disabled(!notifications.enabled)
            } header: {
                Text("Privacy")
            } footer: {
                Text("Previews can include workspace names and the agent’s question. With previews off, notifications show only that a session needs attention or finished its turn.")
            }
        }
        .formStyle(.grouped)
        .navigationTitle("Notifications")
        .task(id: phase) {
            if phase == .active { await notifications.refreshAuthorization() }
        }
    }
}
