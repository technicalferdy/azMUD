import SwiftUI

@main
struct AzmudWatchApp: App {
    @StateObject private var phone = PhoneLink.shared

    var body: some Scene {
        WindowGroup {
            NavigationStack {
                // Vitals first; swipe up (or turn the crown) for Chat, Affects, then Commands.
                TabView {
                    VitalsView()
                    ChannelsView()
                    AffectsView()
                    CommandsView()
                }
                .tabViewStyle(.verticalPage)
            }
            .environmentObject(phone)
            .tint(Theme.gold)
        }
    }
}
