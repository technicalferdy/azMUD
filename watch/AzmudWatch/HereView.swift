import SwiftUI

/// Where you are (from the map): the room, its area, its exits to go by, a walk to Level Up's area, and Recall.
struct HereView: View {
    @EnvironmentObject private var phone: PhoneLink

    private var chosen: LevelUpArea? { phone.levelUpAreas.first { $0.chosen } }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 8) {
                VStack(alignment: .leading, spacing: 1) {
                    Text(phone.room ?? "Not seen yet").font(.headline).foregroundStyle(Theme.text)
                    if let zone = phone.zone {
                        Text(zone).font(.caption2).foregroundStyle(Theme.dim)
                    } else if phone.room == nil {
                        Text("Type look on the phone, or tap Look.").font(.caption2).foregroundStyle(Theme.dim)
                    }
                }
                if !phone.exits.isEmpty {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 40), spacing: 4)], spacing: 4) {
                        ForEach(phone.exits, id: \.self) { exit in
                            Button(exit) { phone.command(exit) }
                                .font(.footnote.weight(.bold))
                                .tint(Theme.key)
                        }
                    }
                }
                Button { phone.command("look") } label: { Label("Look", systemImage: "eye") }.tint(Theme.key)
                if let chosen, !chosen.here {
                    Button { phone.levelUp("walk", area: chosen.id) } label: {
                        Label("Walk to \(chosen.name)", systemImage: "figure.walk").lineLimit(1)
                    }
                    .tint(Theme.key)
                }
                Button("Recall") { phone.command("recall") }.tint(Theme.key)
            }
        }
        .navigationTitle("Here")
        .containerBackground(Theme.background, for: .tabView)
    }
}
