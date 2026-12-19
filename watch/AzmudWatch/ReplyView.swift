import SwiftUI

/// A reply in a window: dictate, scribble or pick a quick one. The phone sends it with the window's command.
struct ReplyView: View {
    @EnvironmentObject private var phone: PhoneLink
    @Environment(\.dismiss) private var dismiss
    let name: String
    /// A tell: whom it goes to (picked, or whoever told you last); nil for a channel.
    var to: String? = nil

    private static let quick = ["omw", "brb", "ty!", "on my way", "lol"]

    private var window: ChatWindow? { phone.windows.first { $0.name == name } }

    var body: some View {
        ScrollView {
            VStack(spacing: 8) {
                if let reply = window?.reply {
                    Text("Sends: \(sends(reply)) …").font(.footnote).foregroundStyle(Theme.dim)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
                if window?.spoken == true, let languages = phone.languages, !languages.isEmpty {
                    NavigationLink {
                        LanguageView()
                    } label: {
                        HStack {
                            Image(systemName: "globe")
                            Text(phone.language?.capitalized ?? "Language").lineLimit(1)
                        }
                    }
                    .foregroundStyle(Theme.text)
                }
                TextFieldLink(prompt: Text("Message")) {
                    Label("Dictate or write", systemImage: "mic.fill").fontWeight(.semibold)
                } onSubmit: { text in
                    send(text)
                }
                .tint(Theme.gold)
                ForEach(Self.quick, id: \.self) { text in
                    Button(text) { send(text) }
                        .foregroundStyle(Theme.text)
                        .tint(Theme.key)
                }
            }
        }
        .navigationTitle((to ?? window?.to).map { "To \($0)" } ?? name)
        .containerBackground(Theme.background, for: .navigation)
    }

    /// What goes in front of the reply: "tell aerin" for a tell to someone picked, else the window's command.
    private func sends(_ reply: String) -> String {
        guard let to, reply.hasPrefix("tell") else { return reply }
        return "tell " + to.lowercased()
    }

    private func send(_ text: String) {
        guard let window else { return }
        if window.reply?.hasPrefix("tell") == true { phone.reply(in: window, to: to, text) } else { phone.reply(in: window, text) }
        dismiss()
    }
}
