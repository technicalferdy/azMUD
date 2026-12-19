package com.azmud.wear

import android.app.RemoteInput
import android.content.Intent
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.wear.input.RemoteInputIntentHelper
import kotlinx.coroutines.delay
import kotlin.math.ceil
import kotlin.math.roundToInt

/** Side padding that keeps text off the round screen's edges. */
private val Sides = PaddingValues(start = 26.dp, end = 26.dp, top = 22.dp, bottom = 36.dp)

/** A scrolling page: the time, a title, and its rows (the bezel scrolls it while it shows). */
@Composable
private fun ListPage(title: String?, active: Boolean, content: androidx.compose.foundation.lazy.LazyListScope.() -> Unit) {
    val list = rememberLazyListState()
    LazyColumn(
        state = list,
        modifier = Modifier.fillMaxSize().background(Theme.background).rotary(list, active),
        contentPadding = Sides,
        verticalArrangement = Arrangement.spacedBy(6.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        item { Clock() }
        if (title != null) item { Title(title) }
        content()
    }
}

// ------------------------------------------------------------------ Vitals

/** The main page: who, the connection, the room and the tick, the gauges, what is unread, Group and updates. */
@Composable
fun VitalsPage(active: Boolean, openGroup: () -> Unit, openUpdate: () -> Unit) {
    val s = PhoneLink.state
    ListPage(s.character, active) {
        item {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.Center, modifier = Modifier.fillMaxWidth()) {
                Box(Modifier.size(7.dp).clip(CircleShape).background(if (s.connected) Theme.moves else Theme.hp))
                Spacer(Modifier.width(5.dp))
                T(
                    when {
                        !s.heard -> "Open azMUD on your phone"
                        s.connected -> "Connected · ${s.session}"
                        else -> "Not connected"
                    }, size = 11, color = Theme.muted, lines = 1,
                )
            }
        }
        if (s.room != null || s.tickAt != null) item {
            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                T("📍 ", size = 12, color = Theme.accent)
                T(s.room ?: "—", size = 13, lines = 1, modifier = Modifier.weight(1f))
                s.tickAt?.let { TickCount(it) }
            }
        }
        s.levelUp?.let { levelUp ->
            item { T("⬆ $levelUp", size = 12, color = Theme.accent, lines = 2, modifier = Modifier.fillMaxWidth()) }
        }
        items(s.gauges, key = { it.id }) { gauge ->
            Column(Modifier.fillMaxWidth()) {
                Row(Modifier.fillMaxWidth()) {
                    T(Theme.labelOf(gauge), size = 12, color = Theme.colorOf(gauge), bold = true, modifier = Modifier.weight(1f))
                    T("${gauge.value.toInt()}/${gauge.max.toInt()}", size = 12)
                }
                Spacer(Modifier.height(3.dp))
                Bar(if (gauge.max > 0) (gauge.value / gauge.max).toFloat() else 0f, Theme.colorOf(gauge), height = 8)
            }
        }
        val unread = PhoneLink.unreadTotal
        if (unread > 0) item { T("$unread unread in Chat", size = 12, color = Theme.accent, bold = true, center = true, modifier = Modifier.fillMaxWidth()) }
        item {
            Pill(onClick = openGroup) {
                T("Group", size = 14, bold = true, modifier = Modifier.weight(1f))
                if (s.group.isNotEmpty()) T("${s.group.size}", size = 12, color = Theme.muted)
            }
        }
        item {
            val status = Updater.status
            Pill(onClick = openUpdate, color = if (status is Updater.Status.Available) Theme.accent else Theme.key) {
                T(
                    if (status is Updater.Status.Available) "Update to ${status.version}" else "Check for Updates",
                    size = 13, bold = true, color = if (status is Updater.Status.Available) Theme.onAccent else Theme.text,
                    center = true, modifier = Modifier.fillMaxWidth(),
                )
            }
        }
    }
}

/** "Tick: 23", counting down by itself between the phone's updates. */
@Composable
private fun TickCount(tickAt: Long) {
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(tickAt) {
        while (true) {
            now = System.currentTimeMillis()
            delay(1000)
        }
    }
    val left = maxOf(0, ceil((tickAt - now) / 1000.0).toInt())
    T("Tick: $left", size = 13, color = Theme.accent, bold = true)
}

// ------------------------------------------------------------------ Chat

/** Chat: each window, newest first, with its last line and what is unread. */
@Composable
fun ChatPage(active: Boolean, open: (String) -> Unit) {
    val s = PhoneLink.state
    ListPage("Chat", active) {
        if (s.windows.isEmpty()) item { T("Nothing captured yet.", size = 13, color = Theme.muted, center = true) }
        items(s.windows, key = { it.name }) { window ->
            Column(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(20.dp)).background(Theme.key)
                    .clickableNoRipple { open(window.name) }.padding(horizontal = 14.dp, vertical = 8.dp)
            ) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    T(window.name, size = 14, color = Theme.accent, bold = true, lines = 1, modifier = Modifier.weight(1f))
                    val unread = PhoneLink.unread(window)
                    if (unread > 0) Badge(unread)
                }
                T(window.lines.lastOrNull()?.text ?: "Nothing yet", size = 12,
                    color = if (window.lines.isEmpty()) Theme.muted else Theme.text, lines = 2)
            }
        }
    }
}

/** One window's lines, newest at the bottom, and Reply when the window has a command for it. */
@Composable
fun WindowScreen(name: String, reply: () -> Unit) {
    val window = PhoneLink.state.windows.firstOrNull { it.name == name }
    val list = rememberLazyListState()
    LaunchedEffect(window?.lines?.lastOrNull()?.id) {
        window?.let { PhoneLink.markRead(it) }
        val count = list.layoutInfo.totalItemsCount
        if (count > 0) list.scrollToItem(count - 1)
    }
    LazyColumn(
        state = list,
        modifier = Modifier.fillMaxSize().background(Theme.background).rotary(list),
        contentPadding = Sides,
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        item { Clock() }
        item { Title(name) }
        items(window?.lines ?: emptyList(), key = { it.id }) { line -> T(line.text, size = 13) }
        if (window?.reply != null) item {
            Pill(color = Theme.accent, onClick = reply) {
                T(window.to?.let { "↩ Reply to $it" } ?: "↩ Reply", size = 14, color = Theme.onAccent, bold = true,
                    center = true, modifier = Modifier.fillMaxWidth())
            }
        }
    }
}

/** A reply: speak or type (the watch's own input), or a quick one; the language for spoken channels. */
@Composable
fun ReplyScreen(name: String, language: () -> Unit, done: () -> Unit) {
    val s = PhoneLink.state
    val window = s.windows.firstOrNull { it.name == name } ?: return
    val input = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        val text = result.data?.let { RemoteInput.getResultsFromIntent(it) }?.getCharSequence("message")?.toString()
        if (!text.isNullOrBlank()) {
            PhoneLink.reply(window, text)
            done()
        }
    }
    ListPage(window.to?.let { "To $it" } ?: name, true) {
        window.reply?.let { item { T("Sends: $it …", size = 11, color = Theme.muted, center = true, modifier = Modifier.fillMaxWidth()) } }
        if (window.spoken && !s.languages.isNullOrEmpty()) item {
            Pill(onClick = language) {
                T("🌐 ${s.language?.replaceFirstChar { it.uppercase() } ?: "Language"}", size = 14, center = true, modifier = Modifier.fillMaxWidth())
            }
        }
        item {
            Pill(color = Theme.accent, onClick = {
                val intent: Intent = RemoteInputIntentHelper.createActionRemoteInputIntent()
                RemoteInputIntentHelper.putRemoteInputsExtra(intent, listOf(RemoteInput.Builder("message").setLabel("Message").build()))
                input.launch(intent)
            }) {
                T("🎤 Speak or type", size = 14, color = Theme.onAccent, bold = true, center = true, modifier = Modifier.fillMaxWidth())
            }
        }
        items(listOf("omw", "brb", "ty!", "on my way", "lol")) { quick ->
            Pill(onClick = { PhoneLink.reply(window, quick); done() }) {
                T(quick, size = 14, bold = true, center = true, modifier = Modifier.fillMaxWidth())
            }
        }
    }
}

/** The languages the character can speak: a tap switches (DSL's "speak <language>"). */
@Composable
fun LanguageScreen(done: () -> Unit) {
    val s = PhoneLink.state
    ListPage("Language", true) {
        items(s.languages ?: emptyList()) { language ->
            Pill(onClick = { PhoneLink.speak(language); done() }) {
                T(language.replaceFirstChar { it.uppercase() }, size = 14, modifier = Modifier.weight(1f))
                if (language == s.language) T("✓", size = 14, color = Theme.accent, bold = true)
            }
        }
    }
}

// ------------------------------------------------------------------ Affects

/** The spells, shortest first, each with its ticks, about how long that is, and a bar that empties. */
@Composable
fun AffectsPage(active: Boolean) {
    val s = PhoneLink.state
    ListPage(if (s.spells.isEmpty()) "Affects" else "Affects · ${s.spells.size}", active) {
        if (s.spells.isEmpty() && s.affects.isEmpty()) item { T("No affects.", size = 13, color = Theme.muted, center = true) }
        items(s.spells, key = { it.name }) { spell ->
            val color = if (spell.ticks <= 2) Theme.hp else Theme.accent
            Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).background(Theme.key).padding(horizontal = 12.dp, vertical = 7.dp)) {
                Row(Modifier.fillMaxWidth()) {
                    T(spell.name.split(' ').joinToString(" ") { w -> w.replaceFirstChar { it.uppercase() } }, size = 13, bold = true, lines = 1, modifier = Modifier.weight(1f))
                    T(if (spell.permanent) "∞" else "${spell.ticks}", size = 14, bold = true, color = if (spell.permanent) Theme.muted else color)
                }
                if (!spell.permanent) {
                    Spacer(Modifier.height(4.dp))
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Bar(if (spell.longest > 0) spell.ticks.toFloat() / spell.longest else 1f, color, height = 4, modifier = Modifier.weight(1f))
                        Spacer(Modifier.width(6.dp))
                        val minutes = (spell.ticks * 41 / 60.0).roundToInt()
                        T(if (minutes < 1) "<1m" else if (minutes >= 60) "~${minutes / 60}h ${minutes % 60}m" else "~${minutes}m", size = 10, color = Theme.muted)
                    }
                }
            }
        }
        if (s.spells.isEmpty()) items(s.affects) { line -> T(line, size = 12) }
    }
}

// ------------------------------------------------------------------ Group

/** The group (DSL's "group", asked for quietly when this opens): each member's HP, mana and moves. */
@Composable
fun GroupScreen() {
    val s = PhoneLink.state
    LaunchedEffect(Unit) { PhoneLink.refreshGroup() }
    ListPage("Group", true) {
        if (s.group.isEmpty()) item { T(if (s.connected) "Asking the game…" else "Not connected.", size = 13, color = Theme.muted, center = true) }
        items(s.group, key = { it.name }) { m ->
            Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).background(Theme.key).padding(horizontal = 12.dp, vertical = 7.dp),
                verticalArrangement = Arrangement.spacedBy(3.dp)) {
                Row(Modifier.fillMaxWidth()) {
                    T(m.name, size = 13, color = Theme.accent, bold = true, modifier = Modifier.weight(1f))
                    T("${m.level} ${m.className}", size = 10, color = Theme.muted)
                }
                Percent(m.hp, Theme.hp)
                Percent(m.mana, Theme.mana)
                Percent(m.moves, Theme.moves)
            }
        }
        item { Pill(onClick = { PhoneLink.refreshGroup() }) { T("Refresh", size = 13, center = true, modifier = Modifier.fillMaxWidth()) } }
    }
}

@Composable
private fun Percent(value: Int, color: androidx.compose.ui.graphics.Color) {
    Row(verticalAlignment = Alignment.CenterVertically) {
        Bar(value / 100f, color, height = 5, modifier = Modifier.weight(1f))
        Spacer(Modifier.width(6.dp))
        T("$value%", size = 10, modifier = Modifier.width(32.dp))
    }
}

// ------------------------------------------------------------------ Commands

/** The eight directions with look in the middle, then rest and drink. */
@Composable
fun CommandsPage(active: Boolean) {
    val connected = PhoneLink.state.connected
    ListPage("Commands", active) {
        listOf(listOf("nw", "n", "ne"), listOf("w", "look", "e"), listOf("sw", "s", "se"), listOf("rest", "drink")).forEach { row ->
            item {
                Row(Modifier.fillMaxWidth().padding(horizontal = if (row.size == 2) 18.dp else 0.dp), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                    row.forEach { command ->
                        Box(
                            Modifier.weight(1f).height(38.dp).clip(RoundedCornerShape(19.dp)).background(Theme.key)
                                .clickableNoRipple { if (connected) PhoneLink.command(command) },
                            contentAlignment = Alignment.Center,
                        ) { T(command, size = 14, bold = true, color = if (connected) Theme.text else Theme.muted) }
                    }
                }
            }
        }
    }
}

// ------------------------------------------------------------------ Updates

/** Check for Updates: what was found, the download, or what Android needs first. */
@Composable
fun UpdateScreen() {
    val context = LocalContext.current
    val status = Updater.status
    LaunchedEffect(Unit) { if (status is Updater.Status.Idle || status is Updater.Status.UpToDate) Updater.check(quiet = false) }
    ListPage("Updates", true) {
        item { T("This watch has ${Updater.installed}.", size = 12, color = Theme.muted, center = true, modifier = Modifier.fillMaxWidth()) }
        item {
            when (status) {
                is Updater.Status.Idle, is Updater.Status.Checking -> T("Checking…", size = 14, center = true, modifier = Modifier.fillMaxWidth())
                is Updater.Status.UpToDate -> T("Up to date.", size = 14, center = true, modifier = Modifier.fillMaxWidth())
                is Updater.Status.Available -> Pill(color = Theme.accent, onClick = { Updater.install(context, status.version, status.url) }) {
                    T("Install ${status.version}", size = 14, color = Theme.onAccent, bold = true, center = true, modifier = Modifier.fillMaxWidth())
                }
                is Updater.Status.Downloading -> Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    T("Downloading ${status.version}…", size = 13, center = true, modifier = Modifier.fillMaxWidth())
                    Bar(status.progress, Theme.accent, height = 6)
                }
                is Updater.Status.NeedsPermission -> Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    T("Allow azMUD to install updates, then try again.", size = 12, center = true, modifier = Modifier.fillMaxWidth())
                    Pill(onClick = { Updater.openPermission(context) }) { T("Open Settings", size = 13, center = true, modifier = Modifier.fillMaxWidth()) }
                    Pill(color = Theme.accent, onClick = { Updater.install(context, status.version, status.url) }) {
                        T("Try Again", size = 13, color = Theme.onAccent, bold = true, center = true, modifier = Modifier.fillMaxWidth())
                    }
                }
                is Updater.Status.Failed -> Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    T(status.message, size = 12, center = true, modifier = Modifier.fillMaxWidth())
                    Pill(onClick = { Updater.check(quiet = false) }) { T("Check Again", size = 13, center = true, modifier = Modifier.fillMaxWidth()) }
                }
            }
        }
    }
}
