package com.azmud.wear

import android.content.Context
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import org.json.JSONObject

/**
 * The phone app's theme (Prefs › Theme), sent with the state: the watch follows it and remembers the last one. Until
 * the phone has sent one, Tavern's colours, as in the mock-ups.
 */
object Theme {
    var background by mutableStateOf(Color.Black)
    var accent by mutableStateOf(hex("#D9A441")!!)
    var onAccent by mutableStateOf(Color.Black)
    var text by mutableStateOf(hex("#EFE4CC")!!)
    var muted by mutableStateOf(hex("#A3957A")!!)
    var key by mutableStateOf(hex("#2B2219")!!)
    var track by mutableStateOf(hex("#26211C")!!)
    var hp by mutableStateOf(hex("#E0533D")!!)
    var mana by mutableStateOf(hex("#4A8FE0")!!)
    var moves by mutableStateOf(hex("#5BBF6A")!!)

    private const val PREFS = "theme"

    /** The last theme the phone sent (at start). */
    fun restore(context: Context) {
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).getString("colors", null)?.let {
            runCatching { apply(JSONObject(it)) }
        }
    }

    /** The phone's colours (#RRGGBB by name). */
    fun update(context: Context, colors: JSONObject) {
        val text = colors.toString()
        val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
        if (prefs.getString("colors", null) == text) return
        prefs.edit().putString("colors", text).apply()
        apply(colors)
    }

    private fun apply(colors: JSONObject) {
        fun get(name: String) = hex(colors.optString(name))
        get("background")?.let { background = it }
        get("accent")?.let { accent = it }
        get("onAccent")?.let { onAccent = it }
        get("text")?.let { text = it }
        get("muted")?.let { muted = it }
        get("key")?.let { key = it }
        get("track")?.let { track = it }
        get("hp")?.let { hp = it }
        get("mp")?.let { mana = it }
        get("mv")?.let { moves = it }
    }

    fun hex(text: String?): Color? {
        val digits = text?.trim()?.removePrefix("#") ?: return null
        if (digits.length != 6) return null
        val value = digits.toLongOrNull(16) ?: return null
        return Color(0xFF000000 or value)
    }

    /** HP, Mana and Moves by the caption ("HP", "MP", "MV"), else by the id's last part; other gauges in the accent. */
    fun colorOf(gauge: Gauge): Color {
        val names = listOf(gauge.caption.lowercase(), gauge.id.lowercase().split(':', '.').last())
        for (name in names) when (name) {
            "hp", "health", "hit points" -> return hp
            "mp", "mana", "sp" -> return mana
            "mv", "moves", "move", "movement" -> return moves
        }
        return accent
    }

    fun labelOf(gauge: Gauge) = when (gauge.caption.lowercase()) {
        "mp" -> "Mana"
        "mv" -> "Moves"
        else -> gauge.caption
    }
}
