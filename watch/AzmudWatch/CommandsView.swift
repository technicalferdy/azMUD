import SwiftUI

/// Commands, with where you are: the room and its area, the eight directions with look in the middle (the ways out of
/// this room outlined in gold), up and down and any other way out, rest and drink, Recall, and a walk to Level Up's area.
struct CommandsView: View {
    @EnvironmentObject private var phone: PhoneLink

    private let pad = ["nw", "n", "ne", "w", "look", "e", "sw", "s", "se"]
    private let extras = ["rest", "drink"]

    /// The ways out that are not on the pad: up and down always (outlined when open), then any other ("enter", "portal").
    private var others: [String] {
        let onPad = Set(pad + ["u", "d"])
        return ["u", "d"] + phone.exits.filter { !onPad.contains($0) }
    }

    private var chosen: LevelUpArea? { phone.levelUpAreas.first { $0.chosen } }

    var body: some View {
        ScrollView {
            VStack(spacing: 5) {
                PlaceHeader()
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 5), count: 3), spacing: 5) {
                    ForEach(pad, id: \.self) { key($0) }
                }
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 5), count: min(3, others.count)), spacing: 5) {
                    ForEach(others, id: \.self) { key($0) }
                }
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 5), count: 2), spacing: 5) {
                    ForEach(extras, id: \.self) { key($0) }
                }
                if let chosen, !chosen.here {
                    Button { phone.levelUp("walk", area: chosen.id) } label: {
                        Label("Walk to \(chosen.name)", systemImage: "figure.walk").lineLimit(1)
                    }
                    .tint(Theme.key)
                }
                Button("Recall") { phone.command("recall") }.tint(Theme.key)
            }
        }
        .navigationTitle("Commands")
        .containerBackground(Theme.background, for: .tabView)
        .disabled(!phone.connected)
        .opacity(phone.connected ? 1 : 0.5)
    }

    private func key(_ command: String) -> some View {
        // Outlined: a way out of this room (only once the room's exits are known).
        let open = phone.exits.contains(command)
        return Button {
            phone.command(command)
        } label: {
            Text(Self.label(command)).font(.system(size: 15, weight: .bold)).foregroundStyle(open ? Theme.gold : Theme.text)
                .lineLimit(1).minimumScaleFactor(0.7)
                .frame(maxWidth: .infinity, minHeight: 34)
                .background(RoundedRectangle(cornerRadius: 10).fill(Theme.key))
                .overlay(RoundedRectangle(cornerRadius: 10).stroke(open ? Theme.gold : .clear, lineWidth: 2))
        }
        .buttonStyle(.plain)
    }

    private static func label(_ command: String) -> String {
        switch command {
        case "u": return "up"
        case "d": return "down"
        default: return command
        }
    }
}
