package com.azmud.wear

import android.content.Context
import android.os.VibrationEffect
import android.os.Vibrator
import android.os.VibratorManager
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.google.android.gms.wearable.DataClient
import com.google.android.gms.wearable.DataEvent
import com.google.android.gms.wearable.DataEventBuffer
import com.google.android.gms.wearable.Wearable
import org.json.JSONArray
import org.json.JSONObject

/**
 * The link to azMUD on the phone (Google's Wearable Data Layer), which holds the MUD connection. The phone puts the
 * state in a data item ("/azmud/state", JSON); the watch sends commands and replies as messages ("/azmud/to-phone").
 * The same messages as the Apple Watch app's.
 */
object PhoneLink : DataClient.OnDataChangedListener {
    private const val STATE_PATH = "/azmud/state"
    private const val TO_PHONE_PATH = "/azmud/to-phone"

    var state by mutableStateOf(PhoneState())
        private set

    /** The newest line seen in each window (what is unread is newer). */
    private val seen = mutableStateMapOf<String, Long>()

    private lateinit var app: Context

    fun start(context: Context) {
        app = context.applicationContext
        Theme.restore(app)
        app.getSharedPreferences("seen", Context.MODE_PRIVATE).all.forEach { (k, v) -> if (v is Long) seen[k] = v }
        val data = Wearable.getDataClient(app)
        data.addListener(this)
        // The newest state, even if it came while the app was closed.
        data.dataItems.addOnSuccessListener { items ->
            items.forEach { item -> if (item.uri.path == STATE_PATH) item.data?.let { receive(String(it, Charsets.UTF_8)) } }
            items.release()
        }
        hello()
    }

    fun stop() {
        if (::app.isInitialized) Wearable.getDataClient(app).removeListener(this)
    }

    override fun onDataChanged(events: DataEventBuffer) {
        events.forEach { event ->
            if (event.type == DataEvent.TYPE_CHANGED && event.dataItem.uri.path == STATE_PATH)
                event.dataItem.data?.let { receive(String(it, Charsets.UTF_8)) }
        }
    }

    // ---------------------------------------------------------------- unread

    fun unread(window: ChatWindow): Int {
        val last = seen[window.name] ?: 0L
        return window.lines.count { it.id > last }
    }

    val unreadTotal get() = state.windows.sumOf { unread(it) }

    fun markRead(window: ChatWindow) {
        val newest = window.lines.lastOrNull()?.id ?: return
        if (seen[window.name] == newest) return
        seen[window.name] = newest
        app.getSharedPreferences("seen", Context.MODE_PRIVATE).edit().putLong(window.name, newest).apply()
    }

    // ---------------------------------------------------------------- sending

    /** A command as typed on the phone ("n", "rest", "drink"). */
    fun command(text: String) {
        send(JSONObject().put("type", "command").put("text", text))
        tap(20)
    }

    /** A reply in a window: the phone puts the window's command in front ("tell aerin omw"). */
    fun reply(window: ChatWindow, text: String) {
        val trimmed = text.trim()
        if (trimmed.isEmpty()) return
        send(JSONObject().put("type", "reply").put("window", window.name).put("text", trimmed))
        tap(40)
    }

    /** Switches the language spoken (DSL's "speak <language>"). */
    fun speak(language: String) = command("speak $language")

    /** Asks the game for the group quietly (the phone keeps the reply off its screen). */
    fun refreshGroup() = send(JSONObject().put("type", "group"))

    /** Asks the phone for the state now, and says which version this is (the phone offers updates for it). */
    fun hello() = send(JSONObject().put("type", "hello").put("platform", "wear").put("version", BuildConfig.VERSION_NAME))

    private fun send(message: JSONObject) {
        if (!::app.isInitialized) return
        val bytes = message.toString().toByteArray(Charsets.UTF_8)
        Wearable.getNodeClient(app).connectedNodes.addOnSuccessListener { nodes ->
            nodes.forEach { node -> Wearable.getMessageClient(app).sendMessage(node.id, TO_PHONE_PATH, bytes) }
        }
    }

    // ---------------------------------------------------------------- haptics

    private fun tap(ms: Long, strong: Boolean = false) {
        if (!::app.isInitialized) return
        val vibrator = (if (android.os.Build.VERSION.SDK_INT >= 31) app.getSystemService(VibratorManager::class.java)?.defaultVibrator
        else @Suppress("DEPRECATION") app.getSystemService(Vibrator::class.java)) ?: return
        vibrator.vibrate(VibrationEffect.createOneShot(ms, if (strong) 255 else VibrationEffect.DEFAULT_AMPLITUDE))
    }

    // ---------------------------------------------------------------- the state

    private fun receive(json: String) {
        val s = runCatching { JSONObject(json) }.getOrNull() ?: return
        if (s.optString("type") != "state") return
        s.optJSONObject("theme")?.let { Theme.update(app, it) }
        val windows = s.optJSONArray("windows").objects().map { w ->
            ChatWindow(
                name = w.optString("name"),
                reply = w.optStringOrNull("reply"),
                to = w.optStringOrNull("to"),
                spoken = w.optBoolean("spoken"),
                lines = w.optJSONArray("lines").objects().map { ChatLine(it.optLong("id"), it.optString("text")) },
            )
        }
        val new = PhoneState(
            heard = true,
            character = s.optString("character", "azMUD"),
            session = s.optString("session"),
            connected = s.optBoolean("connected"),
            room = s.optStringOrNull("room"),
            levelUp = s.optStringOrNull("levelUp"),
            tickAt = if (s.isNull("tickAt")) null else s.optLong("tickAt"),
            gauges = s.optJSONArray("gauges").objects().map {
                Gauge(it.optString("id"), it.optString("caption"), it.optDouble("value", 0.0), it.optDouble("max", 0.0))
            },
            windows = windows,
            affects = s.optJSONArray("affects").strings(),
            spells = s.optJSONArray("spells").objects().map {
                Spell(it.optString("name"), it.optInt("ticks", -1), it.optInt("longest", 0))
            }.sortedWith(compareBy<Spell>({ it.permanent }, { if (it.permanent) 0 else it.ticks }, { it.name })),
            group = s.optJSONArray("group").objects().map {
                GroupMember(it.optString("name"), it.optInt("level"), it.optString("class"), it.optInt("hp"), it.optInt("mana"), it.optInt("moves"))
            },
            language = s.optStringOrNull("language"),
            languages = if (s.isNull("languages")) null else s.optJSONArray("languages").strings(),
            update = s.optJSONObject("wearUpdate")?.let { it.optString("version") to it.optString("url") },
        )
        // A tap for a new tell while the app is open; a strong one when the connection drops.
        val old = state
        val newestBefore = old.windows.flatMap { it.lines }.maxOfOrNull { it.id } ?: 0L
        if (old.windows.isNotEmpty() && windows.any { w -> w.reply?.startsWith("tell") == true && w.lines.any { it.id > newestBefore } }) tap(120)
        if (old.connected && !new.connected) tap(400, strong = true)
        state = new
        // An update the phone offers: download it and ask (Updater keeps it from starting twice).
        new.update?.let { (version, url) -> Updater.offeredByPhone(app, version, url) }
    }
}

private fun JSONArray?.objects(): List<JSONObject> =
    if (this == null) emptyList() else (0 until length()).mapNotNull { optJSONObject(it) }

private fun JSONArray?.strings(): List<String> =
    if (this == null) emptyList() else (0 until length()).mapNotNull { if (isNull(it)) null else optString(it) }

private fun JSONObject.optStringOrNull(name: String): String? = if (isNull(name)) null else optString(name).ifEmpty { null }
