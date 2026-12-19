import SwiftUI

/// Level Up, a page of its own: while it runs, how it is going with Pause and Stop; otherwise the areas to start.
struct LevelUpPage: View {
    @EnvironmentObject private var phone: PhoneLink

    var body: some View {
        Group {
            if let info = phone.levelUpInfo {
                LevelUpRunning(info: info)
            } else {
                LevelUpAreas()
            }
        }
        .navigationTitle("Level Up")
        .containerBackground(Theme.background, for: .tabView)
    }
}

/// The run: its state, the area and step, what it fights, the lap, kills and experience an hour, HP and the time, and
/// Pause (or Resume) and Stop.
private struct LevelUpRunning: View {
    @EnvironmentObject private var phone: PhoneLink
    let info: LevelUpInfo

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 8) {
                VStack(alignment: .leading, spacing: 1) {
                    Text(info.state).font(.title3.weight(.bold)).foregroundStyle(info.paused ? Theme.dim : Theme.gold)
                    Text("\(info.area) · step \(info.step)/\(info.steps)").font(.footnote).foregroundStyle(Theme.text)
                    if !info.detail.isEmpty {
                        Text(info.detail).font(.caption2).foregroundStyle(Theme.dim).lineLimit(2)
                    }
                }
                TimelineView(.periodic(from: .now, by: 1)) { context in
                    VStack(spacing: 6) {
                        HStack {
                            stat("\(info.lap)", "lap")
                            stat("\(info.kills)", "kills")
                            stat(info.xpPerHour(at: context.date), "xp/h")
                        }
                        .padding(.vertical, 4)
                        .overlay(alignment: .top) { Divider() }
                        .overlay(alignment: .bottom) { Divider() }
                        HStack(spacing: 6) {
                            Text("HP").font(.caption2.weight(.bold)).foregroundStyle(Theme.hp)
                            bar(hpFraction, Theme.hp)
                            Text(info.elapsed(at: context.date)).font(.caption2).foregroundStyle(Theme.text).monospacedDigit()
                        }
                    }
                }
                HStack(spacing: 6) {
                    if info.active {
                        Button {
                            phone.levelUp(info.paused ? "resume" : "pause")
                        } label: {
                            Label(info.paused ? "Resume" : "Pause", systemImage: info.paused ? "play.fill" : "pause.fill")
                                .fontWeight(.semibold)
                        }
                        .tint(Theme.gold)
                    }
                    Button {
                        phone.levelUp("stop")
                    } label: {
                        Label(info.active ? "Stop" : "Clear", systemImage: info.active ? "stop.fill" : "xmark")
                    }
                    .tint(Theme.key)
                }
            }
        }
    }

    /// HP from the phone's gauges (the one shown red).
    private var hpFraction: Double {
        guard let hp = phone.gauges.first(where: { Theme.label(of: $0) == "HP" }) ?? phone.gauges.first, hp.max > 0 else { return 1 }
        return min(1, max(0, hp.value / hp.max))
    }

    private func stat(_ value: String, _ label: String) -> some View {
        VStack(spacing: 0) {
            Text(value).font(.headline).foregroundStyle(Theme.text).monospacedDigit()
            Text(label).font(.caption2).foregroundStyle(Theme.dim)
        }
        .frame(maxWidth: .infinity)
    }

    private func bar(_ fraction: Double, _ color: Color) -> some View {
        GeometryReader { geo in
            ZStack(alignment: .leading) {
                Capsule().fill(Theme.track)
                Capsule().fill(color).frame(width: geo.size.width * fraction)
            }
        }
        .frame(height: 6)
    }
}

/// The areas to start: the one chosen on the phone first, then those for your level. Tapping one checks where it starts.
private struct LevelUpAreas: View {
    @EnvironmentObject private var phone: PhoneLink

    var body: some View {
        List {
            if phone.levelUpAreas.isEmpty {
                Text(phone.connected ? "Choose an area in Level Up on your iPhone." : "Not connected.")
                    .font(.footnote).foregroundStyle(Theme.dim)
            }
            ForEach(phone.levelUpAreas) { area in
                NavigationLink {
                    LevelUpStart(areaId: area.id)
                } label: {
                    HStack {
                        VStack(alignment: .leading, spacing: 1) {
                            Text(area.name).font(.headline).foregroundStyle(area.chosen ? Theme.gold : Theme.text).lineLimit(1)
                            Text(note(area)).font(.caption2).foregroundStyle(Theme.dim)
                        }
                        Spacer(minLength: 4)
                        if !area.levels.isEmpty {
                            Text(area.levels).font(.caption2.weight(.bold)).foregroundStyle(Theme.gold)
                                .padding(.horizontal, 6).padding(.vertical, 2)
                                .background(Capsule().fill(Theme.key))
                        }
                    }
                }
            }
        }
    }

    private func note(_ area: LevelUpArea) -> String {
        if area.here { return "\(area.steps) steps · you're at the start" }
        if let walk = area.walk { return "\(area.steps) steps · \(walk) to walk there" }
        return "\(area.steps) steps"
    }
}

/// Before starting: where you are and where the area starts; walk there first (the map's way, or the area's own path),
/// start here anyway, or go back.
struct LevelUpStart: View {
    @EnvironmentObject private var phone: PhoneLink
    @Environment(\.dismiss) private var dismiss
    let areaId: String

    private var area: LevelUpArea? { phone.levelUpAreas.first { $0.id == areaId } }

    var body: some View {
        ScrollView {
            if let area {
                VStack(alignment: .leading, spacing: 8) {
                    place("You", phone.room ?? "not seen yet (look)", Theme.text)
                    place("Start", area.start.isEmpty ? "its first room" : area.start, area.here ? Theme.moves : Theme.warning)
                    if area.here {
                        Text("You're at the start.").font(.footnote).foregroundStyle(Theme.dim)
                        Button { begin("start") } label: { Label("Start", systemImage: "play.fill").fontWeight(.semibold) }
                            .tint(Theme.gold)
                    } else {
                        Text(area.walk.map { "The map knows the way: \($0) steps." } ?? "It walks the area's own path there.")
                            .font(.footnote).foregroundStyle(Theme.dim)
                        Button { begin("walkstart") } label: {
                            Label("Walk there, then start", systemImage: "figure.walk").fontWeight(.semibold)
                        }
                        .tint(Theme.gold)
                        Button("Start here") { begin("start") }.tint(Theme.key)
                    }
                    Button("Cancel") { dismiss() }.tint(Theme.key)
                }
            }
        }
        .navigationTitle(area?.name ?? "Level Up")
        .containerBackground(Theme.background, for: .navigation)
    }

    private func place(_ label: String, _ room: String, _ color: Color) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 6) {
            Text(label).font(.caption2).foregroundStyle(Theme.dim).frame(width: 34, alignment: .leading)
            Text(room).font(.footnote).foregroundStyle(color)
        }
    }

    private func begin(_ action: String) {
        phone.levelUp(action, area: areaId)
        dismiss()
    }
}
