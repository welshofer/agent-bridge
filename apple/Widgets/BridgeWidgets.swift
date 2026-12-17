import ActivityKit
import Foundation
import SwiftUI
import WidgetKit

@main
struct BridgeWidgets: WidgetBundle {
    var body: some Widget {
        SessionsWidget()
        SessionsActivity()
    }
}

private struct SnapshotEntry: TimelineEntry {
    let date: Date
    let snapshot: BridgeSnapshot?

    init(date: Date = .now, snapshot: BridgeSnapshot?) {
        self.date = date
        self.snapshot = snapshot
    }

    init(_ context: ActivityViewContext<BridgeActivityAttributes>) {
        self.init(date: context.isStale ? context.state.staleDate : .now, snapshot: context.state)
    }

    var current: BridgeSnapshot? {
        snapshot?.current(at: max(date, .now))
    }

    var needsYou: Bool { (current?.waiting ?? 0) > 0 }
    var url: URL? { snapshot?.waitingURL(at: max(date, .now)) ?? BridgeSnapshot.allSessionsURL }
    var tint: Color {
        guard let current else { return .secondary }
        if current.waiting > 0 { return .orange }
        return current.working > 0 ? .teal : .indigo
    }

    var symbol: String {
        if current == nil { return snapshot == nil ? "terminal" : "clock" }
        if needsYou { return "questionmark.bubble.fill" }
        if current?.total == 0 { return "rectangle.stack" }
        return (current?.working ?? 0) > 0 ? "waveform" : "moon.fill"
    }

    var headline: String {
        guard let current else { return snapshot == nil ? "Open Slipgates" : "Open to refresh" }
        if needsYou { return "\(current.waiting) waiting" }
        if current.working > 0 { return "\(current.working) working" }
        return current.total == 0 ? "No sessions" : "All idle"
    }
}

private struct SessionProvider: TimelineProvider {
    func placeholder(in _: Context) -> SnapshotEntry {
        SnapshotEntry(snapshot: BridgeSnapshot(total: 6, waiting: 2, working: 3, updatedAt: .now))
    }

    func getSnapshot(in context: Context, completion: @escaping @Sendable (SnapshotEntry) -> Void) {
        completion(context.isPreview ? placeholder(in: context) : SnapshotEntry(snapshot: BridgeSnapshot.read()))
    }

    func getTimeline(in _: Context, completion: @escaping @Sendable (Timeline<SnapshotEntry>) -> Void) {
        let entry = SnapshotEntry(snapshot: BridgeSnapshot.read())
        guard let current = entry.current else {
            completion(Timeline(entries: [entry], policy: .never))
            return
        }
        // WidgetKit can delay the next refresh. Schedule expiry in this timeline too.
        let expired = SnapshotEntry(date: current.staleDate, snapshot: current)
        completion(Timeline(entries: [entry, expired], policy: .after(current.staleDate)))
    }
}

private struct SessionsWidget: Widget {
    var body: some WidgetConfiguration {
        StaticConfiguration(kind: "BridgeSessions", provider: SessionProvider()) { entry in
            SessionWidgetView(entry: entry)
                .containerBackground(.fill.tertiary, for: .widget)
                .widgetURL(entry.url)
                .privacySensitive()
        }
        .configurationDisplayName("Slipgates")
        .description("See how many sessions are working or waiting for you.")
        .supportedFamilies([.systemSmall, .systemMedium, .systemLarge, .accessoryCircular, .accessoryRectangular, .accessoryInline])
    }
}

private struct SessionWidgetView: View {
    @Environment(\.widgetFamily) private var family
    let entry: SnapshotEntry

    var body: some View {
        switch family {
        case .accessoryInline:
            Label(entry.headline, systemImage: entry.symbol)
        case .accessoryCircular:
            ZStack {
                AccessoryWidgetBackground()
                VStack(spacing: 0) {
                    Image(systemName: entry.symbol).font(.caption)
                    CompactCount(entry: entry)
                }
            }.accessibilityElement(children: .combine)
        case .accessoryRectangular:
            VStack(alignment: .leading) {
                Label(entry.snapshot?.demo == true ? "Demo sessions" : "Slipgates", systemImage: entry.symbol).font(.headline).widgetAccentable()
                Text(entry.headline)
                if let current = entry.current, entry.needsYou { Text("\(current.working) working") }
            }.lineLimit(1).minimumScaleFactor(0.75)
        case .systemMedium, .systemLarge:
            SessionDestinations(entry: entry, spacious: family == .systemLarge)
        default:
            SessionSummary(entry: entry, compact: family == .systemSmall)
        }
    }
}

private struct SessionRing: View {
    let mix: BridgeSnapshot.Mix
    let symbol: String
    var large = false

    var body: some View {
        let width: CGFloat = large ? 10 : 6
        ZStack {
            Circle().stroke(.secondary.opacity(0.24), lineWidth: width)
            arc(from: mix.waitingEnd, to: mix.workingEnd, tint: .teal, width: width)
            arc(from: 0, to: mix.waitingEnd, tint: .orange, width: width)
                .widgetAccentable()
            Image(systemName: symbol)
                .font(large ? .title : .callout)
                .foregroundStyle(.primary)
        }
        .padding(width / 2)
        .frame(width: large ? 96 : 48, height: large ? 96 : 48)
        .accessibilityHidden(true)
    }

    @ViewBuilder private func arc(from start: Double, to end: Double, tint: Color, width: CGFloat) -> some View {
        if end > start {
            let gap = end - start == 1 ? 0 : min(0.009, (end - start) / 4)
            Circle().trim(from: start + gap, to: end - gap)
                .stroke(tint.gradient, lineWidth: width)
                .rotationEffect(.degrees(-90))
        }
    }
}

private struct SessionDestinations: View {
    let entry: SnapshotEntry
    let spacious: Bool

    var body: some View {
        if let value = entry.current, let all = BridgeSnapshot.allSessionsURL {
            VStack(alignment: .leading, spacing: spacious ? 18 : 8) {
                HStack {
                    Label(value.demo == true ? "Demo sessions" : "Slipgates", systemImage: "terminal.fill")
                        .font(.subheadline.bold()).widgetAccentable()
                    Spacer()
                    Text(value.updatedAt, style: .time).font(.caption).foregroundStyle(.secondary)
                }
                if spacious, let mix = value.mix(at: max(entry.date, .now)) {
                    HStack(spacing: 24) {
                        SessionRing(mix: mix, symbol: entry.symbol, large: true)
                        VStack(alignment: .leading, spacing: 8) {
                            Label { Text("\(value.waiting) waiting") } icon: { Image(systemName: "questionmark.bubble.fill").foregroundStyle(.orange) }
                            Label { Text("\(value.working) working") } icon: { Image(systemName: "waveform").foregroundStyle(.teal) }
                            Label { Text("\(mix.idle) idle") } icon: { Image(systemName: "moon.fill").foregroundStyle(Color.secondary) }
                        }
                        .font(.subheadline.weight(.medium))
                        .labelStyle(.titleAndIcon)
                        .lineLimit(1).minimumScaleFactor(0.75)
                    }
                    .frame(maxWidth: .infinity)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(mix.description)
                }
                HStack(spacing: 10) {
                    Link(destination: all) {
                        tile("All sessions", count: value.total, symbol: "rectangle.stack", tint: .teal)
                    }
                    if let waiting = value.waitingURL(at: max(entry.date, .now)) {
                        Link(destination: waiting) {
                            tile("Waiting", count: value.waiting, symbol: "questionmark.bubble.fill", tint: .orange)
                        }
                    } else {
                        Link(destination: all) {
                            tile("Working", count: value.working, symbol: "waveform", tint: .teal)
                        }
                    }
                }
            }
            .buttonStyle(.plain)
            .monospacedDigit().privacySensitive()
        } else {
            SessionSummary(entry: entry)
        }
    }

    private func tile(_ name: LocalizedStringKey, count: Int, symbol: String, tint: Color) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Label { Text(name) } icon: { Image(systemName: symbol).foregroundStyle(tint).widgetAccentable() }
                .font(.caption.bold()).foregroundStyle(.primary)
            Text(count, format: .number).foregroundStyle(.primary).font(.system(spacious ? .largeTitle : .title, design: .rounded, weight: .bold))
        }
        .lineLimit(1).minimumScaleFactor(0.7)
        .padding(.horizontal, 12).padding(.vertical, 6)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .leading)
        .background(tint.opacity(0.11), in: .rect(cornerRadius: 16))
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
    }
}

private struct SessionSummary: View {
    let entry: SnapshotEntry
    var compact = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Label(entry.snapshot?.demo == true ? "Demo sessions" : "Slipgates", systemImage: "terminal.fill")
                .font(.subheadline.bold()).widgetAccentable()
            if let current = entry.current, current.total > 0 {
                if compact, let mix = current.mix(at: max(entry.date, .now)),
                   let priority = current.activitySummary(at: max(entry.date, .now))
                {
                    HStack(spacing: 10) {
                        SessionRing(mix: mix, symbol: entry.symbol)
                        VStack(alignment: .leading, spacing: 0) {
                            Text(priority.compact).font(.system(.title, design: .rounded, weight: .bold))
                            Text(entry.needsYou ? "waiting" : current.working > 0 ? "working" : "idle")
                                .font(.caption.weight(.semibold))
                        }
                    }
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(mix.description)
                    Text(entry.needsYou ? "\(current.working) working · \(mix.idle) idle" : "\(current.total) total")
                        .font(.caption).foregroundStyle(.secondary)
                } else {
                    HStack {
                        metric(current.total, "Sessions")
                        metric(current.working, "Working")
                        metric(current.waiting, "Waiting").widgetAccentable(entry.needsYou)
                    }
                }
            } else {
                Text(entry.headline).font(.headline)
            }
            if let snapshot = entry.snapshot {
                HStack(spacing: 4) {
                    Text(entry.current == nil ? "Last seen" : "Updated")
                    Text(snapshot.updatedAt, style: .time)
                }.font(.caption).foregroundStyle(.secondary)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .lineLimit(1).minimumScaleFactor(0.7)
        .monospacedDigit().privacySensitive()
    }

    private func metric(_ count: Int, _ title: LocalizedStringKey) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(count, format: .number).font(.title.bold())
            Text(title).font(.caption)
        }
        .accessibilityElement(children: .combine)
        .frame(maxWidth: .infinity, alignment: .leading)
    }
}

private struct CompactCount: View {
    let entry: SnapshotEntry

    var body: some View {
        if let count = entry.snapshot?.activitySummary(at: max(entry.date, .now)) {
            Text(count.compact).monospacedDigit()
                .contentTransition(.numericText())
                .accessibilityLabel(entry.snapshot?.demo == true ? "Demo, " + count.label : count.label)
                .privacySensitive()
        } else {
            Text("–").accessibilityLabel(entry.headline)
        }
    }
}

private struct ActivityDetail: View {
    let entry: SnapshotEntry
    var island = false

    var body: some View {
        let date = max(entry.date, Date.now)
        VStack(alignment: .leading, spacing: 12) {
            if !island {
                HStack {
                    Label(entry.snapshot?.demo == true ? "Demo sessions" : "Slipgates", systemImage: "terminal.fill")
                        .font(.subheadline.weight(.semibold))
                    Spacer()
                    if let current = entry.current {
                        Text(current.updatedAt, style: .time)
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
            if let summary = entry.snapshot?.activitySummary(at: date),
               let mix = entry.snapshot?.mix(at: date)
            {
                if island {
                    ViewThatFits(in: .horizontal) {
                        HStack(spacing: 12) {
                            title(summary)
                            Spacer(minLength: 0)
                            detail(summary)
                        }.fixedSize(horizontal: true, vertical: false)
                        VStack(alignment: .leading, spacing: 4) {
                            title(summary)
                            detail(summary)
                        }
                    }
                } else {
                    HStack(spacing: 16) {
                        SessionRing(mix: mix, symbol: entry.symbol)
                        VStack(alignment: .leading, spacing: 2) {
                            title(summary)
                            detail(summary)
                        }
                    }
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(mix.description)
                }
            } else {
                Label(entry.headline, systemImage: entry.symbol)
                    .font(.headline)
            }
        }
        .lineLimit(1).minimumScaleFactor(0.72)
        .frame(maxWidth: .infinity, alignment: .leading)
        .monospacedDigit().privacySensitive()
    }

    private func title(_ summary: BridgeSnapshot.ActivitySummary) -> some View {
        Text(summary.label)
            .font(.system(island ? .headline : .title2, design: .rounded, weight: .bold))
            .contentTransition(.numericText(value: Double(summary.count)))
            .padding(.horizontal, island ? 10 : 0)
            .padding(.vertical, island ? 5 : 0)
            .background(entry.tint.opacity(island ? 0.22 : 0), in: .capsule)
    }

    private func detail(_ summary: BridgeSnapshot.ActivitySummary) -> some View {
        Text(summary.detail)
            .font(island ? .caption : .subheadline)
            .foregroundStyle(.primary.opacity(0.78))
    }
}

private struct SessionsActivity: Widget {
    var body: some WidgetConfiguration {
        ActivityConfiguration(for: BridgeActivityAttributes.self) { context in
            let entry = SnapshotEntry(context)
            ActivityDetail(entry: entry).padding().widgetURL(entry.url)
        } dynamicIsland: { context in
            let entry = SnapshotEntry(context)
            let icon = Image(systemName: entry.symbol).foregroundStyle(entry.tint)
                .accessibilityLabel(entry.snapshot?.demo == true ? "Demo, " + entry.headline : entry.headline).privacySensitive()
            return DynamicIsland {
                DynamicIslandExpandedRegion(.leading) {
                    Label(entry.snapshot?.demo == true ? "Demo" : "Slipgates", systemImage: entry.symbol)
                        .font(.headline).foregroundStyle(entry.tint).lineLimit(1).privacySensitive()
                }
                DynamicIslandExpandedRegion(.trailing) {
                    if let current = entry.current {
                        Text(current.updatedAt, style: .time).font(.caption).monospacedDigit().privacySensitive()
                    }
                }
                DynamicIslandExpandedRegion(.bottom) {
                    ActivityDetail(entry: entry, island: true).padding(.horizontal, 8)
                }
            } compactLeading: {
                icon
            } compactTrailing: {
                CompactCount(entry: entry)
            } minimal: {
                icon
            }
            .widgetURL(entry.url)
            .keylineTint(entry.tint)
        }
    }
}

#if DEBUG
    #Preview("Home Screen", as: .systemSmall) {
        SessionsWidget()
    } timeline: {
        SnapshotEntry(snapshot: BridgeSnapshot(total: 6, waiting: 2, working: 3, updatedAt: .now))
        SnapshotEntry(snapshot: BridgeSnapshot(total: 1, waiting: 0, working: 0, updatedAt: .now))
        SnapshotEntry(snapshot: nil)
    }

    #Preview("Work in progress", as: .systemMedium) {
        SessionsWidget()
    } timeline: {
        SnapshotEntry(snapshot: BridgeSnapshot(total: 6, waiting: 0, working: 3, updatedAt: .now))
        SnapshotEntry(snapshot: BridgeSnapshot(total: 6, waiting: 0, working: 3, updatedAt: .now.addingTimeInterval(-360)))
    }

    #Preview("Lock Screen", as: .accessoryRectangular) {
        SessionsWidget()
    } timeline: {
        SnapshotEntry(snapshot: BridgeSnapshot(total: 6, waiting: 1, working: 3, updatedAt: .now))
    }

    #Preview("Sessions", as: .content, using: BridgeActivityAttributes()) {
        SessionsActivity()
    } contentStates: {
        BridgeSnapshot(total: 3, waiting: 0, working: 2, updatedAt: .now)
        BridgeSnapshot(total: 3, waiting: 1, working: 1, updatedAt: .now)
    }
#endif
