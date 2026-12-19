import SwiftUI

/// The group (DSL's "group", asked for quietly when this opens), easy to read at a glance: whoever is hurt most on top,
/// HP as a big coloured number and a thick bar (green, amber, then red with an outline under 40%), mana and moves small.
struct GroupView: View {
    @EnvironmentObject private var phone: PhoneLink

    private var members: [GroupMember] { phone.group.sorted { ($0.hp, $0.name) < ($1.hp, $1.name) } }

    var body: some View {
        List {
            if phone.group.isEmpty {
                Text(phone.connected ? "Asking the game…" : "Not connected.").foregroundStyle(Theme.dim)
            } else if let lowest = members.first {
                (Text("\(members.count) in group · lowest ") + Text("\(lowest.name) \(lowest.hp)%").bold().foregroundColor(Self.color(lowest.hp)))
                    .font(.caption2).foregroundStyle(Theme.dim)
                    .listRowBackground(Color.clear)
            }
            ForEach(members) { member in
                HStack(spacing: 8) {
                    VStack(alignment: .leading, spacing: 3) {
                        HStack(alignment: .firstTextBaseline, spacing: 4) {
                            Text(member.name).font(.headline)
                                .foregroundStyle(member.name.caseInsensitiveCompare(phone.character) == .orderedSame ? Theme.gold : Theme.text)
                                .lineLimit(1)
                            Text("\(member.level) \(member.className)").font(.caption2).foregroundStyle(Theme.dim).lineLimit(1)
                        }
                        GeometryReader { geo in
                            ZStack(alignment: .leading) {
                                Capsule().fill(Theme.track)
                                Capsule().fill(Self.color(member.hp))
                                    .frame(width: geo.size.width * CGFloat(min(100, max(0, member.hp))) / 100)
                            }
                        }
                        .frame(height: 8)
                        HStack(spacing: 8) {
                            Text("mana \(member.mana)%").foregroundStyle(Theme.mana)
                            Text("mv \(member.moves)%").foregroundStyle(Theme.moves)
                        }
                        .font(.caption2)
                    }
                    Text("\(member.hp)%").font(.title3.weight(.bold)).foregroundStyle(Self.color(member.hp))
                        .monospacedDigit().lineLimit(1).minimumScaleFactor(0.7)
                }
                .padding(.vertical, 2)
                .listRowBackground(
                    RoundedRectangle(cornerRadius: 14)
                        .fill(Theme.key)
                        .overlay(RoundedRectangle(cornerRadius: 14).stroke(member.hp < 40 ? Self.low : .clear, lineWidth: 2))
                )
            }
            Button {
                phone.refreshGroup()
            } label: {
                Label("Refresh", systemImage: "arrow.clockwise")
            }
            .disabled(!phone.connected)
        }
        .navigationTitle("Group")
        .containerBackground(Theme.background, for: .navigation)
        .onAppear { phone.refreshGroup() }
    }

    static let good = Color(red: 0.37, green: 0.75, blue: 0.42)
    static let okay = Color(red: 0.88, green: 0.72, blue: 0.29)
    static let low = Color(red: 0.88, green: 0.38, blue: 0.35)

    /// HP's colour: green from 70%, amber from 40%, red below.
    static func color(_ hp: Int) -> Color { hp >= 70 ? good : hp >= 40 ? okay : low }
}
