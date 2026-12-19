import SwiftUI

@main
struct AzmudWatchApp: App {
    @StateObject private var phone = PhoneLink.shared

    var body: some Scene {
        WindowGroup {
            NavigationStack {
                // Vitals first; swipe up (or turn the crown) for Chat, Level Up, Here, Affects, then Commands.
                TabView {
                    VitalsView()
                    ChannelsView()
                    LevelUpPage()
                    HereView()
                    AffectsView()
                    CommandsView()
                }
                .tabViewStyle(.verticalPage)
            }
            .environmentObject(phone)
            .tint(Theme.gold)
            // A wrist tap from the phone (Level Up fled, was stopped, or finished).
            .sheet(item: $phone.alert) { alert in
                WristAlertView(alert: alert)
                    .environmentObject(phone)
            }
        }
    }
}

/// Level Up fled, was stopped, or finished: what happened, and Dismiss.
struct WristAlertView: View {
    @Environment(\.dismiss) private var dismiss
    let alert: WristAlert

    private var finished: Bool { alert.title.hasSuffix("finished") }

    var body: some View {
        ScrollView {
            VStack(spacing: 8) {
                Image(systemName: finished ? "checkmark.circle.fill" : "chevron.up.2")
                    .font(.title2.weight(.bold))
                    .foregroundStyle(finished ? Theme.moves : Theme.warning)
                    .frame(width: 52, height: 52)
                    .background(Circle().fill(Theme.key))
                Text(alert.title).font(.headline).foregroundStyle(finished ? Theme.moves : Theme.warning)
                Text(alert.text).font(.footnote).foregroundStyle(Theme.text).multilineTextAlignment(.center)
                Button("Dismiss") { dismiss() }.tint(Theme.gold)
            }
        }
        .containerBackground(Theme.background, for: .navigation)
    }
}
