import SwiftUI

/// Chat, a page of its own (swipe up from Vitals): each captured window, newest first, with its last line and what is unread.
struct ChannelsView: View {
    @EnvironmentObject private var phone: PhoneLink

    var body: some View {
        List {
            if phone.windows.isEmpty {
                Text("Nothing captured yet.").foregroundStyle(Theme.dim)
            }
            ForEach(phone.windows) { window in
                NavigationLink {
                    WindowView(name: window.name)
                } label: {
                    VStack(alignment: .leading, spacing: 2) {
                        HStack {
                            Text(window.name).font(.headline).foregroundStyle(Theme.gold)
                            Spacer()
                            let unread = phone.unread(window)
                            if unread > 0 {
                                Text("\(unread)").font(.caption2.weight(.bold)).foregroundStyle(Theme.onAccent)
                                    .padding(.horizontal, 6).padding(.vertical, 1)
                                    .background(Capsule().fill(Theme.gold))
                            }
                        }
                        Text(window.lines.last?.text ?? "Nothing yet").font(.footnote)
                            .foregroundStyle(window.lines.isEmpty ? Theme.dim : Theme.text).lineLimit(2)
                    }
                }
            }
        }
        .navigationTitle("Chat")
        .containerBackground(Theme.background, for: .tabView)
    }
}

/// Whom to tell back: everyone who told you something lately or whom you told, newest first.
struct TellPickerView: View {
    @EnvironmentObject private var phone: PhoneLink
    let name: String

    private var window: ChatWindow? { phone.windows.first { $0.name == name } }

    var body: some View {
        List {
            ForEach(window?.partners ?? [], id: \.self) { partner in
                NavigationLink {
                    ReplyView(name: name, to: partner)
                } label: {
                    HStack {
                        Text(partner).font(.headline).foregroundStyle(Theme.text)
                        Spacer()
                        if partner == window?.to {
                            Text("last").font(.caption2).foregroundStyle(Theme.dim)
                        }
                    }
                }
            }
        }
        .navigationTitle("Tell whom?")
        .containerBackground(Theme.background, for: .navigation)
    }
}

/// One window's lines, newest at the bottom, and Reply when the window has a command for it.
struct WindowView: View {
    @EnvironmentObject private var phone: PhoneLink
    let name: String

    private var window: ChatWindow? { phone.windows.first { $0.name == name } }

    var body: some View {
        ScrollViewReader { reader in
            ScrollView {
                VStack(alignment: .leading, spacing: 6) {
                    ForEach(window?.lines ?? []) { line in
                        Text(line.text).font(.footnote).foregroundStyle(Theme.text)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .id(line.id)
                    }
                    if let window, window.reply != nil {
                        // Reply to whoever told you last; then Tell for each other person in the recent tells.
                        let to = window.to ?? window.partners.first
                        VStack(spacing: 4) {
                            NavigationLink {
                                ReplyView(name: window.name, to: to)
                            } label: {
                                Label(to.map { "Reply to \($0)" } ?? "Reply", systemImage: "arrowshape.turn.up.left.fill")
                                    .fontWeight(.semibold)
                            }
                            .tint(Theme.gold)
                            if window.reply?.hasPrefix("tell") == true {
                                ForEach(window.partners.filter { $0 != to }.prefix(5), id: \.self) { partner in
                                    NavigationLink {
                                        ReplyView(name: window.name, to: partner)
                                    } label: {
                                        Label("Tell \(partner)", systemImage: "bubble.left").foregroundStyle(Theme.text)
                                    }
                                    .tint(Theme.key)
                                }
                            }
                        }
                        .id(Int64.max)
                    }
                }
            }
            .onAppear { reader.scrollTo(Int64.max, anchor: .bottom) }
        }
        .navigationTitle(name)
        .containerBackground(Theme.background, for: .navigation)
        .onAppear { if let window { phone.markRead(window) } }
        .onChange(of: window) { _, window in if let window { phone.markRead(window) } }
    }
}
