import Foundation
import WatchConnectivity
import WatchKit

/// One gauge from azMUD (#GAUGE): HP, Mana, Moves.
struct Gauge: Identifiable, Equatable {
    let id: String
    let caption: String
    let value: Double
    let max: Double
}

struct ChatLine: Identifiable, Equatable {
    let id: Int64
    let text: String
}

/// A spell on the character (DSL's GMCP affects): ticks left (negative: permanent) and the most it has had.
struct Spell: Identifiable, Equatable {
    var id: String { name }
    let name: String
    let ticks: Int
    let longest: Int
    var permanent: Bool { ticks < 0 }
}

/// One member of the group (DSL's "group": "[51 Ovt] Dontei 100% hp 100% mana 100% mv").
struct GroupMember: Identifiable, Equatable {
    var id: String { name }
    let name: String
    let level: Int
    let className: String
    let hp: Int
    let mana: Int
    let moves: Int
}

/// A captured window (Chat on the phone): its newest lines and the command a reply goes out with.
struct ChatWindow: Identifiable, Equatable {
    var id: String { name }
    let name: String
    /// "tell aerin", "gossip", … or nil: no replies from here.
    let reply: String?
    /// A tells window: whom a reply goes to.
    let to: String?
    /// Said in a language (gossip, clan, tells, kingdom): Reply offers the language.
    let spoken: Bool
    let lines: [ChatLine]
}

/// The link to azMUD on the iPhone, which holds the MUD connection. It sends the state as JSON (under "json"); the
/// watch sends commands and replies back the same way.
final class PhoneLink: NSObject, ObservableObject, WCSessionDelegate {
    static let shared = PhoneLink()

    @Published private(set) var character = "azMUD"
    @Published private(set) var session = ""
    @Published private(set) var connected = false
    @Published private(set) var room: String?
    /// Level Up on the phone: "Asylum · room 4/39 · elf", or nil when it isn't running.
    @Published private(set) var levelUp: String?
    /// When the next tick comes (the watch counts down by itself).
    @Published private(set) var tickAt: Date?
    @Published private(set) var gauges: [Gauge] = []
    @Published private(set) var windows: [ChatWindow] = []
    /// The phone's affects panel (the status window), line by line.
    @Published private(set) var affects: [String] = []
    /// The spells, shortest first, permanent ones last (from GMCP; empty when the MUD does not send them).
    @Published private(set) var spells: [Spell] = []
    @Published private(set) var group: [GroupMember] = []
    /// The language spoken now, and those the character can speak (nil while the phone does not know them yet).
    @Published private(set) var language: String?
    @Published private(set) var languages: [String]?
    /// Whether the phone has answered at all (until then the screens say so).
    @Published private(set) var heardFromPhone = false
    /// Goes up when the phone's theme changes, so every screen draws again in its colours.
    @Published private(set) var themeVersion = 0
    /// The newest line seen in each window (what is unread is newer).
    @Published private var seen: [String: Int64] = UserDefaults.standard.dictionary(forKey: "seen") as? [String: Int64] ?? [:]

    private override init() {
        Theme.restore()
        super.init()
        guard WCSession.isSupported() else { return }
        WCSession.default.delegate = self
        WCSession.default.activate()
    }

    // MARK: Unread

    func unread(_ window: ChatWindow) -> Int {
        let last = seen[window.name] ?? 0
        return window.lines.filter { $0.id > last }.count
    }

    var unreadTotal: Int { windows.reduce(0) { $0 + unread($1) } }

    func markRead(_ window: ChatWindow) {
        guard let newest = window.lines.last?.id, seen[window.name] != newest else { return }
        seen[window.name] = newest
        UserDefaults.standard.set(seen, forKey: "seen")
    }

    // MARK: Sending

    /// A command as typed on the phone ("n", "rest", "drink").
    func command(_ text: String) {
        send(["type": "command", "text": text])
        WKInterfaceDevice.current().play(.click)
    }

    /// A reply in a window: the phone puts the window's command in front ("tell aerin omw").
    func reply(in window: ChatWindow, _ text: String) {
        let text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        send(["type": "reply", "window": window.name, "text": text])
        WKInterfaceDevice.current().play(.success)
    }

    /// Asks the phone for the state now (the watch app opening).
    func hello() { send(["type": "hello"]) }

    /// Asks the game for the group quietly (the phone keeps the reply off its screen).
    func refreshGroup() { send(["type": "group"]) }

    /// Switches the language spoken (DSL's "speak <language>").
    func speak(_ language: String) { command("speak \(language)") }

    private func send(_ message: [String: String]) {
        guard WCSession.default.activationState == .activated, WCSession.default.isReachable,
              let data = try? JSONSerialization.data(withJSONObject: message),
              let json = String(data: data, encoding: .utf8) else { return }
        WCSession.default.sendMessage(["json": json], replyHandler: nil, errorHandler: nil)
    }

    // MARK: WCSessionDelegate

    func session(_ session: WCSession, activationDidCompleteWith activationState: WCSessionActivationState, error: Error?) {
        let context = session.receivedApplicationContext
        DispatchQueue.main.async {
            self.receive(context)
            self.hello()
        }
    }

    func sessionReachabilityDidChange(_ session: WCSession) {
        if session.isReachable { DispatchQueue.main.async { self.hello() } }
    }

    func session(_ session: WCSession, didReceiveApplicationContext applicationContext: [String: Any]) {
        DispatchQueue.main.async { self.receive(applicationContext) }
    }

    func session(_ session: WCSession, didReceiveMessage message: [String: Any]) {
        DispatchQueue.main.async { self.receive(message) }
    }

    func session(_ session: WCSession, didReceiveMessage message: [String: Any], replyHandler: @escaping ([String: Any]) -> Void) {
        DispatchQueue.main.async { self.receive(message) }
        replyHandler([:])
    }

    // MARK: The state

    private func receive(_ message: [String: Any]) {
        guard let json = message["json"] as? String, let data = json.data(using: .utf8),
              let state = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              state["type"] as? String == "state" else { return }
        heardFromPhone = true
        if let colors = state["theme"] as? [String: Any] {
            if Theme.update(colors.compactMapValues { $0 as? String }) { themeVersion += 1 }
        }
        character = state["character"] as? String ?? "azMUD"
        session = state["session"] as? String ?? ""
        let nowConnected = state["connected"] as? Bool ?? false
        // A strong tap when the connection drops.
        if connected && !nowConnected { WKInterfaceDevice.current().play(.failure) }
        connected = nowConnected
        affects = state["affects"] as? [String] ?? []
        spells = (state["spells"] as? [[String: Any]] ?? []).compactMap { s -> Spell? in
            guard let name = s["name"] as? String else { return nil }
            return Spell(name: name, ticks: s["ticks"] as? Int ?? -1, longest: s["longest"] as? Int ?? 0)
        }
        .sorted { a, b in
            if a.permanent != b.permanent { return !a.permanent }
            return a.permanent ? a.name < b.name : (a.ticks, a.name) < (b.ticks, b.name)
        }
        group = (state["group"] as? [[String: Any]] ?? []).compactMap { m in
            guard let name = m["name"] as? String else { return nil }
            return GroupMember(name: name, level: m["level"] as? Int ?? 0, className: m["class"] as? String ?? "",
                               hp: m["hp"] as? Int ?? 0, mana: m["mana"] as? Int ?? 0, moves: m["moves"] as? Int ?? 0)
        }
        language = state["language"] as? String
        languages = state["languages"] as? [String]
        room = state["room"] as? String
        levelUp = state["levelUp"] as? String
        if let ms = state["tickAt"] as? Double { tickAt = Date(timeIntervalSince1970: ms / 1000) } else { tickAt = nil }
        gauges = (state["gauges"] as? [[String: Any]] ?? []).compactMap { g in
            guard let id = g["id"] as? String else { return nil }
            return Gauge(id: id, caption: g["caption"] as? String ?? id,
                         value: g["value"] as? Double ?? 0, max: g["max"] as? Double ?? 0)
        }
        let newWindows: [ChatWindow] = (state["windows"] as? [[String: Any]] ?? []).compactMap { w in
            guard let name = w["name"] as? String else { return nil }
            let lines = (w["lines"] as? [[String: Any]] ?? []).compactMap { l -> ChatLine? in
                guard let id = (l["id"] as? NSNumber)?.int64Value, let text = l["text"] as? String else { return nil }
                return ChatLine(id: id, text: text)
            }
            return ChatWindow(name: name, reply: w["reply"] as? String, to: w["to"] as? String,
                              spoken: w["spoken"] as? Bool ?? false, lines: lines)
        }
        // A tap on the wrist for a new tell while the watch app is open.
        let newestBefore = windows.flatMap(\.lines).map(\.id).max() ?? 0
        let newTell = newWindows.contains { w in
            w.reply?.hasPrefix("tell") == true && w.lines.contains { $0.id > newestBefore }
        }
        if newTell && !windows.isEmpty { WKInterfaceDevice.current().play(.notification) }
        windows = newWindows
    }
}
