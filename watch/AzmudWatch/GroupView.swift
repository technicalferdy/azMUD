import SwiftUI

/// The group (DSL's "group", asked for quietly when this opens): each member's HP, mana and moves.
struct GroupView: View {
    @EnvironmentObject private var phone: PhoneLink

    var body: some View {
        List {
            if phone.group.isEmpty {
                Text(phone.connected ? "Asking the game…" : "Not connected.").foregroundStyle(Theme.dim)
            }
            ForEach(phone.group) { member in
                VStack(alignment: .leading, spacing: 4) {
                    HStack {
                        Text(member.name).font(.headline).foregroundStyle(Theme.gold)
                        Spacer()
                        Text("\(member.level) \(member.className)").font(.caption2).foregroundStyle(Theme.dim)
                    }
                    bar(member.hp, Theme.hp)
                    bar(member.mana, Theme.mana)
                    bar(member.moves, Theme.moves)
                }
                .padding(.vertical, 2)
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

    /// A percentage as a thin bar with the number beside it.
    private func bar(_ percent: Int, _ color: Color) -> some View {
        HStack(spacing: 6) {
            GeometryReader { geo in
                ZStack(alignment: .leading) {
                    Capsule().fill(Theme.track)
                    Capsule().fill(color).frame(width: geo.size.width * CGFloat(min(100, max(0, percent))) / 100)
                }
            }
            .frame(height: 6)
            Text("\(percent)%").font(.caption2).foregroundStyle(Theme.text).monospacedDigit()
                .frame(width: 38, alignment: .trailing)
        }
    }
}
