package com.azmud.wear

/** One gauge from azMUD (#GAUGE): HP, Mana, Moves. */
data class Gauge(val id: String, val caption: String, val value: Double, val max: Double)

data class ChatLine(val id: Long, val text: String)

/** A captured window (Chat on the phone): its newest lines and the command a reply goes out with. */
data class ChatWindow(
    val name: String,
    /** "tell aerin", "gossip", … or null: no replies from here. */
    val reply: String?,
    /** A tells window: whom a reply goes to. */
    val to: String?,
    /** Said in a language (gossip, clan, tells, kingdom): Reply offers the language. */
    val spoken: Boolean,
    val lines: List<ChatLine>,
)

/** A spell on the character (DSL's GMCP affects): ticks left (negative: permanent) and the most it has had. */
data class Spell(val name: String, val ticks: Int, val longest: Int) {
    val permanent get() = ticks < 0
}

/** One member of the group (DSL's "group": "[51 Ovt] Dontei 100% hp 100% mana 100% mv"). */
data class GroupMember(val name: String, val level: Int, val className: String, val hp: Int, val mana: Int, val moves: Int)

/** Everything the phone sends (one JSON message: the same as the Apple Watch app gets). */
data class PhoneState(
    val heard: Boolean = false,
    val character: String = "azMUD",
    val session: String = "",
    val connected: Boolean = false,
    val room: String? = null,
    /** Level Up on the phone: "Asylum · room 4/39 · elf", or null when it isn't running. */
    val levelUp: String? = null,
    /** When the next tick comes (Unix ms), or null. */
    val tickAt: Long? = null,
    val gauges: List<Gauge> = emptyList(),
    val windows: List<ChatWindow> = emptyList(),
    /** The status window's lines, for a MUD that sends no spells over GMCP. */
    val affects: List<String> = emptyList(),
    val spells: List<Spell> = emptyList(),
    val group: List<GroupMember> = emptyList(),
    val language: String? = null,
    val languages: List<String>? = null,
    /** An update the phone offers: version and APK address. */
    val update: Pair<String, String>? = null,
)
