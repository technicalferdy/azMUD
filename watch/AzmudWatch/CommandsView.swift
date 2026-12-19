import SwiftUI

/// Quick commands: the eight directions with look in the middle, then rest and drink.
struct CommandsView: View {
    @EnvironmentObject private var phone: PhoneLink

    private let pad = ["nw", "n", "ne", "w", "look", "e", "sw", "s", "se"]
    private let extras = ["rest", "drink"]

    var body: some View {
        ScrollView {
            VStack(spacing: 5) {
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 5), count: 3), spacing: 5) {
                    ForEach(pad, id: \.self) { key($0) }
                }
                LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 5), count: 2), spacing: 5) {
                    ForEach(extras, id: \.self) { key($0) }
                }
            }
        }
        .navigationTitle("Commands")
        .containerBackground(Theme.background, for: .tabView)
        .disabled(!phone.connected)
        .opacity(phone.connected ? 1 : 0.5)
    }

    private func key(_ command: String) -> some View {
        Button {
            phone.command(command)
        } label: {
            Text(command).font(.system(size: 15, weight: .bold)).foregroundStyle(Theme.text)
                .frame(maxWidth: .infinity, minHeight: 34)
                .background(RoundedRectangle(cornerRadius: 10).fill(Theme.key))
        }
        .buttonStyle(.plain)
    }
}
