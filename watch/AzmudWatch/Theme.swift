import SwiftUI

/// The phone app's theme (Prefs › Theme), sent with the state: the watch follows it and remembers the last one.
/// Until the phone has sent one, Tavern's high-contrast colours, as in the mock-ups.
enum Theme {
    static private(set) var background = Color.black
    static private(set) var gold = hex("#D9A441")!
    static private(set) var onAccent = Color.black
    static private(set) var text = hex("#EFE4CC")!
    static private(set) var dim = hex("#EFE4CC")!.opacity(0.6)
    static private(set) var key = hex("#2B2219")!
    static private(set) var track = hex("#2B2219")!
    static private(set) var hp = hex("#E0533D")!
    static private(set) var mana = hex("#4A8FE0")!
    static private(set) var moves = hex("#5BBF6A")!
    /// Something to look at (a start room you are not in): orange, whatever the theme.
    static let warning = Color(red: 0.91, green: 0.53, blue: 0.23)

    private static let saved = "theme"

    /// The last theme the phone sent (at start).
    static func restore() {
        if let colors = UserDefaults.standard.dictionary(forKey: saved) as? [String: String] { apply(colors) }
    }

    /// The phone's colours (#RRGGBB by name); true if they changed.
    @discardableResult
    static func update(_ colors: [String: String]) -> Bool {
        if UserDefaults.standard.dictionary(forKey: saved) as? [String: String] == colors { return false }
        UserDefaults.standard.set(colors, forKey: saved)
        apply(colors)
        return true
    }

    private static func apply(_ colors: [String: String]) {
        func set(_ name: String, _ target: inout Color) { if let c = colors[name].flatMap(hex) { target = c } }
        set("background", &background)
        set("accent", &gold)
        set("onAccent", &onAccent)
        set("text", &text)
        set("muted", &dim)
        set("key", &key)
        set("track", &track)
        set("hp", &hp)
        set("mp", &mana)
        set("mv", &moves)
    }

    static func hex(_ text: String) -> Color? {
        var digits = text.trimmingCharacters(in: .whitespaces)
        if digits.hasPrefix("#") { digits.removeFirst() }
        guard digits.count == 6, let value = UInt32(digits, radix: 16) else { return nil }
        return Color(red: Double((value >> 16) & 0xFF) / 255, green: Double((value >> 8) & 0xFF) / 255,
                     blue: Double(value & 0xFF) / 255)
    }

    /// HP, Mana and Moves by the caption ("HP", "MP", "MV": the gauge's id is azMUD's own, such as "gmcp:…"), else by the
    /// id's last part; other gauges in the accent colour.
    static func color(of gauge: Gauge) -> Color {
        let names = [gauge.caption.lowercased(),
                     gauge.id.lowercased().split(whereSeparator: { ":.".contains($0) }).last.map(String.init) ?? ""]
        for name in names {
            switch name {
            case "hp", "health", "hit points": return hp
            case "mp", "mana", "sp": return mana
            case "mv", "moves", "move", "movement": return moves
            default: continue
            }
        }
        return gold
    }

    static func label(of gauge: Gauge) -> String {
        switch gauge.caption.lowercased() {
        case "mp": return "Mana"
        case "mv": return "Moves"
        default: return gauge.caption
        }
    }
}
