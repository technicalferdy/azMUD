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
    /** A tells window: whom you can tell back, newest first (the Reply picker). */
    val partners: List<String> = emptyList(),
)

/** Level Up running on the phone: what the Level Up page shows. */
data class LevelUpInfo(
    val state: String,
    val area: String,
    val step: Int,
    val steps: Int,
    val detail: String,
    val lap: Int,
    val kills: Int,
    val xp: Long,
    /** When it started (Unix ms), or 0. */
    val startedAt: Long,
    val paused: Boolean,
    val active: Boolean,
) {
    /** Experience an hour so far ("48k"), or "–" in the first minute. */
    fun xpPerHour(now: Long): String {
        val ms = now - startedAt
        if (startedAt <= 0 || ms < 60_000) return "–"
        val perHour = xp / (ms / 3_600_000.0)
        return if (perHour >= 1000) "${(perHour / 1000).toInt()}k" else "${perHour.toInt()}"
    }

    /** How long it has run ("1:12:40"). */
    fun elapsed(now: Long): String {
        if (startedAt <= 0) return ""
        val s = ((now - startedAt) / 1000).coerceAtLeast(0)
        return "%d:%02d:%02d".format(s / 3600, s / 60 % 60, s % 60)
    }
}

/** An area Level Up can start from the watch: its start room, whether you are there, and the map's walk there. */
data class LevelUpArea(
    val id: String,
    val name: String,
    val levels: String,
    val steps: Int,
    val start: String,
    val here: Boolean,
    /** Steps the map takes to the start, or null when it can't tell (the area's own path is walked then). */
    val walk: Int?,
    val chosen: Boolean,
)

/** A tap on the wrist from the phone: Level Up fled, was stopped, or finished. */
data class WristAlert(val id: Long, val title: String, val text: String) {
    val finished get() = title.endsWith("finished")
}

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
    /** Level Up: the run (null when it isn't running) and the areas it can start from here. */
    val levelUpInfo: LevelUpInfo? = null,
    val levelUpAreas: List<LevelUpArea> = emptyList(),
    /** The map's area for the room you are in, and the room's exits as the commands that take them. */
    val zone: String? = null,
    val exits: List<String> = emptyList(),
    /** The phone's latest wrist tap (each has a new id). */
    val alert: WristAlert? = null,
)
