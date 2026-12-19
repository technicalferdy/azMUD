import SwiftUI

/// The main screen: who, the connection, the room and the tick, the gauges as bars, and Chat with what is unread.
struct VitalsView: View {
    @EnvironmentObject private var phone: PhoneLink

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 8) {
                HStack(spacing: 5) {
                    Circle().fill(phone.connected ? Theme.moves : Theme.hp).frame(width: 7, height: 7)
                    Text(status).font(.footnote).foregroundStyle(Theme.dim).lineLimit(1)
                }
                if phone.room != nil || phone.tickAt != nil {
                    HStack(spacing: 4) {
                        Image(systemName: "mappin.and.ellipse").foregroundStyle(Theme.gold).font(.footnote)
                        Text(phone.room ?? "—").font(.footnote).foregroundStyle(Theme.text)
                            .lineLimit(1).truncationMode(.tail)
                        Spacer(minLength: 2)
                        if let tickAt = phone.tickAt {
                            TimelineView(.periodic(from: .now, by: 1)) { context in
                                Text("Tick: \(max(0, Int(tickAt.timeIntervalSince(context.date).rounded(.up))))")
                                    .font(.footnote.weight(.bold)).foregroundStyle(Theme.gold).monospacedDigit()
                            }
                        }
                    }
                }
                if let levelUp = phone.levelUp {
                    HStack(spacing: 4) {
                        Image(systemName: "arrow.up.circle.fill").foregroundStyle(Theme.gold).font(.footnote)
                        Text(levelUp).font(.footnote).foregroundStyle(Theme.text).lineLimit(2)
                    }
                }
                ForEach(phone.gauges) { gauge in
                    GaugeBar(gauge: gauge)
                }
                // What is unread in Chat (the next page).
                if phone.unreadTotal > 0 {
                    Label("\(phone.unreadTotal) unread in Chat", systemImage: "bubble.left.and.bubble.right.fill")
                        .font(.footnote.weight(.semibold)).foregroundStyle(Theme.gold)
                        .padding(.top, 2)
                }
                NavigationLink {
                    GroupView()
                } label: {
                    row("person.3.fill", "Group", count: phone.group.count)
                }
                .foregroundStyle(Theme.text)

            }
        }
        .navigationTitle(phone.character)
        .containerBackground(Theme.background, for: .tabView)
    }

    private func row(_ icon: String, _ title: String, count: Int) -> some View {
        HStack {
            Image(systemName: icon)
            Text(title).fontWeight(.semibold)
            Spacer()
            if count > 0 {
                Text("\(count)").font(.footnote.weight(.semibold)).foregroundStyle(Theme.dim)
            }
        }
    }

    private var status: String {
        if !phone.heardFromPhone { return "Open azMUD on your iPhone" }
        return phone.connected ? "Connected · \(phone.session)" : "Not connected"
    }
}

private struct GaugeBar: View {
    let gauge: Gauge

    var body: some View {
        let fraction = gauge.max > 0 ? min(1, max(0, gauge.value / gauge.max)) : 0
        VStack(alignment: .leading, spacing: 2) {
            HStack {
                Text(Theme.label(of: gauge)).font(.caption2.weight(.semibold)).foregroundStyle(Theme.dim)
                Spacer()
                Text("\(Int(gauge.value))/\(Int(gauge.max))").font(.caption2.weight(.semibold))
                    .foregroundStyle(Theme.text).monospacedDigit()
            }
            GeometryReader { geo in
                ZStack(alignment: .leading) {
                    Capsule().fill(Theme.track)
                    Capsule().fill(Theme.color(of: gauge)).frame(width: geo.size.width * fraction)
                }
            }
            .frame(height: 8)
        }
    }
}
