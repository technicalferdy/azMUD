import SwiftUI

/// A page of its own (swipe up from Vitals): the spells on the character, shortest first, each with the ticks left, about
/// how long that is, and a bar that empties as it runs out (red for the last two ticks). Permanent ones come last.
/// For a MUD that sends no spells over GMCP, the status window's lines instead.
struct AffectsView: View {
    @EnvironmentObject private var phone: PhoneLink

    /// DSL's tick: about 41 seconds.
    private static let tickSeconds = 41.0

    var body: some View {
        List {
            if phone.spells.isEmpty && phone.affects.isEmpty {
                Text("No affects.").foregroundStyle(Theme.dim)
            }
            ForEach(phone.spells) { spell in
                SpellRow(spell: spell, tickSeconds: Self.tickSeconds)
            }
            if phone.spells.isEmpty {
                ForEach(Array(phone.affects.enumerated()), id: \.offset) { _, line in
                    Text(line).font(.footnote).foregroundStyle(Theme.text)
                }
            }
        }
        .navigationTitle(phone.spells.isEmpty ? "Affects" : "Affects · \(phone.spells.count)")
        .containerBackground(Theme.background, for: .tabView)
    }
}

private struct SpellRow: View {
    let spell: Spell
    let tickSeconds: Double

    private var color: Color { spell.ticks <= 2 ? Theme.hp : Theme.gold }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .firstTextBaseline) {
                Text(spell.name.capitalized).font(.system(size: 15, weight: .semibold)).foregroundStyle(Theme.text)
                    .lineLimit(1)
                Spacer(minLength: 4)
                if spell.permanent {
                    Text("∞").font(.system(size: 16, weight: .bold)).foregroundStyle(Theme.dim)
                } else {
                    Text("\(spell.ticks)").font(.system(size: 16, weight: .bold)).foregroundStyle(color).monospacedDigit()
                }
            }
            if !spell.permanent {
                HStack(spacing: 6) {
                    GeometryReader { geo in
                        ZStack(alignment: .leading) {
                            Capsule().fill(Theme.track)
                            Capsule().fill(color).frame(width: geo.size.width * fraction)
                        }
                    }
                    .frame(height: 4)
                    Text(remaining).font(.caption2).foregroundStyle(Theme.dim).monospacedDigit()
                }
            }
        }
        .padding(.vertical, 2)
    }

    private var fraction: CGFloat {
        spell.longest > 0 ? CGFloat(min(1, max(0, Double(spell.ticks) / Double(spell.longest)))) : 1
    }

    /// About how long is left: "~8m", "~1h 5m", "<1m".
    private var remaining: String {
        let minutes = Int((Double(spell.ticks) * tickSeconds / 60).rounded())
        if minutes < 1 { return "<1m" }
        return minutes >= 60 ? "~\(minutes / 60)h \(minutes % 60)m" : "~\(minutes)m"
    }
}
