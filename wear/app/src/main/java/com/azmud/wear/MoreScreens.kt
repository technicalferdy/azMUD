package com.azmud.wear

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.items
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay

/** Orange for something to look at (a start room you are not in, a run that fled), whatever the theme. */
private val Warning = Color(0xFFE8873A)
private val Good = Color(0xFF5FBF6A)
private val Okay = Color(0xFFE0B84A)
private val Low = Color(0xFFE0605A)

/** HP's colour in the group: green from 70%, amber from 40%, red below. */
private fun hpColor(hp: Int) = if (hp >= 70) Good else if (hp >= 40) Okay else Low

/** The time, once a second (the run's clock and experience an hour). */
@Composable
private fun rememberNow(): Long {
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(Unit) {
        while (true) {
            delay(1000)
            now = System.currentTimeMillis()
        }
    }
    return now
}

// ------------------------------------------------------------------ Level Up

/** Level Up, a page of its own: while it runs, how it is going with Pause and Stop; otherwise the areas to start. */
@Composable
fun LevelUpPage(active: Boolean, openStart: (String) -> Unit) {
    val s = PhoneLink.state
    val info = s.levelUpInfo
    ListPage("⌃ Level Up", active) {
        if (info != null) {
            item {
                Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                    T(info.state, size = 20, color = if (info.paused) Theme.muted else Theme.accent, bold = true, center = true)
                    T("${info.area} · ${info.step}/${info.steps}", size = 13, center = true, lines = 1)
                    if (info.detail.isNotEmpty()) T(info.detail, size = 11, color = Theme.muted, center = true, lines = 2)
                }
            }
            item {
                val now = rememberNow()
                Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(5.dp)) {
                    Row(Modifier.fillMaxWidth()) {
                        Stat("${info.lap}", "lap", Modifier.weight(1f))
                        Stat("${info.kills}", "kills", Modifier.weight(1f))
                        Stat(info.xpPerHour(now), "xp/h", Modifier.weight(1f))
                    }
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        T("HP ", size = 11, color = Theme.hp, bold = true)
                        val hp = s.gauges.firstOrNull { Theme.labelOf(it) == "HP" } ?: s.gauges.firstOrNull()
                        Bar(if (hp != null && hp.max > 0) (hp.value / hp.max).toFloat() else 1f, Theme.hp, height = 6, modifier = Modifier.weight(1f))
                        T("  ${info.elapsed(now)}", size = 11)
                    }
                }
            }
            item {
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(5.dp)) {
                    if (info.active) {
                        Pill(Modifier.weight(1f), color = Theme.accent, onClick = { PhoneLink.levelUp(if (info.paused) "resume" else "pause") }) {
                            T(if (info.paused) "▶ Resume" else "❚❚ Pause", size = 13, color = Theme.onAccent, bold = true, center = true, modifier = Modifier.fillMaxWidth())
                        }
                    }
                    Pill(Modifier.weight(1f), onClick = { PhoneLink.levelUp("stop") }) {
                        T(if (info.active) "■ Stop" else "Clear", size = 13, bold = true, center = true, modifier = Modifier.fillMaxWidth())
                    }
                }
            }
        } else {
            if (s.levelUpAreas.isEmpty()) item {
                T(if (s.connected) "Choose an area in Level Up on your phone." else "Not connected.", size = 12, color = Theme.muted, center = true)
            }
            items(s.levelUpAreas, key = { it.id }) { area ->
                Pill(onClick = { openStart(area.id) }) {
                    Column(Modifier.weight(1f)) {
                        T(area.name, size = 14, bold = true, color = if (area.chosen) Theme.accent else Theme.text, lines = 1)
                        T(
                            when {
                                area.here -> "${area.steps} steps · at the start"
                                area.walk != null -> "${area.steps} steps · ${area.walk} to walk"
                                else -> "${area.steps} steps"
                            }, size = 10, color = Theme.muted, lines = 1,
                        )
                    }
                    if (area.levels.isNotEmpty()) T(area.levels, size = 11, color = Theme.accent, bold = true)
                }
            }
        }
    }
}

@Composable
private fun Stat(value: String, label: String, modifier: Modifier) {
    Column(modifier, horizontalAlignment = Alignment.CenterHorizontally) {
        T(value, size = 17, bold = true, center = true)
        T(label, size = 10, color = Theme.muted, center = true)
    }
}

/** Before starting: where you are and where the area starts; walk there first, start here anyway, or go back. */
@Composable
fun LevelUpStartScreen(areaId: String, done: () -> Unit) {
    val s = PhoneLink.state
    val area = s.levelUpAreas.firstOrNull { it.id == areaId } ?: return
    fun begin(action: String) {
        PhoneLink.levelUp(action, areaId)
        done()
    }
    ListPage(area.name, true) {
        item {
            Column(Modifier.fillMaxWidth(), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                T("You: ${s.room ?: "not seen yet (look)"}", size = 12, center = true, modifier = Modifier.fillMaxWidth())
                T("Start: ${area.start.ifEmpty { "its first room" }}", size = 12, color = if (area.here) Good else Warning,
                    center = true, modifier = Modifier.fillMaxWidth())
            }
        }
        if (area.here) {
            item {
                Pill(color = Theme.accent, onClick = { begin("start") }) {
                    T("▶ Start", size = 14, color = Theme.onAccent, bold = true, center = true, modifier = Modifier.fillMaxWidth())
                }
            }
        } else {
            item {
                T(area.walk?.let { "The map knows the way: $it steps." } ?: "It walks the area's own path there.",
                    size = 11, color = Theme.muted, center = true, modifier = Modifier.fillMaxWidth())
            }
            item {
                Pill(color = Theme.accent, onClick = { begin("walkstart") }) {
                    T("Walk there, then start", size = 13, color = Theme.onAccent, bold = true, center = true, modifier = Modifier.fillMaxWidth())
                }
            }
            item { Pill(onClick = { begin("start") }) { T("Start here", size = 13, center = true, modifier = Modifier.fillMaxWidth()) } }
        }
        item { Pill(onClick = done) { T("Cancel", size = 13, center = true, modifier = Modifier.fillMaxWidth()) } }
    }
}

// ------------------------------------------------------------------ Here

/** Where you are (from the map): the room, its area, its exits to go by, a walk to Level Up's area, and Recall. */
@Composable
fun HerePage(active: Boolean) {
    val s = PhoneLink.state
    val chosen = s.levelUpAreas.firstOrNull { it.chosen }
    ListPage("📍 Here", active) {
        item {
            Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                T(s.room ?: "Not seen yet", size = 16, bold = true, center = true, lines = 2)
                s.zone?.let { T(it, size = 11, color = Theme.muted, center = true, lines = 1) }
            }
        }
        if (s.exits.isNotEmpty()) {
            s.exits.chunked(4).forEach { row ->
                item {
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(4.dp, Alignment.CenterHorizontally)) {
                        row.forEach { exit ->
                            Box(
                                Modifier.size(width = 44.dp, height = 38.dp).clip(RoundedCornerShape(19.dp)).background(Theme.key)
                                    .clickableNoRipple { PhoneLink.command(exit) },
                                contentAlignment = Alignment.Center,
                            ) { T(exit, size = 14, bold = true, center = true) }
                        }
                    }
                }
            }
        }
        item { Pill(onClick = { PhoneLink.command("look") }) { T("Look", size = 13, center = true, modifier = Modifier.fillMaxWidth()) } }
        if (chosen != null && !chosen.here) item {
            Pill(onClick = { PhoneLink.levelUp("walk", chosen.id) }) {
                T("Walk to ${chosen.name}", size = 13, center = true, lines = 1, modifier = Modifier.fillMaxWidth())
            }
        }
        item { Pill(onClick = { PhoneLink.command("recall") }) { T("Recall", size = 13, center = true, modifier = Modifier.fillMaxWidth()) } }
    }
}

// ------------------------------------------------------------------ Group

/**
 * The group (asked for quietly when this opens), easy to read at a glance: whoever is hurt most on top, HP as a big
 * coloured number and a thick bar (green, amber, then red with an outline under 40%), mana and moves small.
 */
@Composable
fun GroupScreen() {
    val s = PhoneLink.state
    LaunchedEffect(Unit) { PhoneLink.refreshGroup() }
    val members = s.group.sortedWith(compareBy({ it.hp }, { it.name }))
    ListPage("Group", true) {
        if (members.isEmpty()) item { T(if (s.connected) "Asking the game…" else "Not connected.", size = 13, color = Theme.muted, center = true) }
        members.firstOrNull()?.let { lowest ->
            item { T("lowest ${lowest.name} ${lowest.hp}%", size = 11, color = hpColor(lowest.hp), bold = true, center = true, modifier = Modifier.fillMaxWidth()) }
        }
        items(members, key = { it.name }) { m ->
            val you = m.name.equals(s.character, ignoreCase = true)
            Row(
                Modifier.fillMaxWidth().clip(RoundedCornerShape(16.dp)).background(Theme.key)
                    .let { if (m.hp < 40) it.border(2.dp, Low, RoundedCornerShape(16.dp)) else it }
                    .padding(horizontal = 12.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        T(m.name, size = 14, bold = true, color = if (you) Theme.accent else Theme.text, lines = 1)
                        T("  ${m.level} ${m.className}", size = 10, color = Theme.muted, lines = 1)
                    }
                    Bar(m.hp / 100f, hpColor(m.hp), height = 7)
                    Row {
                        T("mana ${m.mana}%", size = 10, color = Theme.mana)
                        T("  mv ${m.moves}%", size = 10, color = Theme.moves)
                    }
                }
                Spacer(Modifier.width(6.dp))
                T("${m.hp}%", size = 19, bold = true, color = hpColor(m.hp))
            }
        }
        item { Pill(onClick = { PhoneLink.refreshGroup() }) { T("Refresh", size = 13, center = true, modifier = Modifier.fillMaxWidth()) } }
    }
}

// ------------------------------------------------------------------ Tells

/** Whom to tell back: everyone who told you something lately or whom you told, newest first. */
@Composable
fun TellPickerScreen(name: String, pick: (String) -> Unit) {
    val window = PhoneLink.state.windows.firstOrNull { it.name == name } ?: return
    ListPage("Tell whom?", true) {
        items(window.partners) { partner ->
            Pill(onClick = { pick(partner) }) {
                T(partner, size = 15, bold = true, modifier = Modifier.weight(1f))
                if (partner == window.to) T("last", size = 10, color = Theme.muted)
            }
        }
    }
}

// ------------------------------------------------------------------ wrist taps

/** Level Up fled, was stopped, or finished: what happened, and Dismiss. */
@Composable
fun AlertScreen(alert: WristAlert, dismiss: () -> Unit) {
    val color = if (alert.finished) Good else Warning
    ListPage(null, true) {
        item {
            Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
                Box(Modifier.size(56.dp).clip(CircleShape).background(Theme.key), contentAlignment = Alignment.Center) {
                    T(if (alert.finished) "✓" else "⌃", size = 26, color = color, bold = true, center = true)
                }
            }
        }
        item { T(alert.title, size = 18, color = color, bold = true, center = true, modifier = Modifier.fillMaxWidth()) }
        item { T(alert.text, size = 13, center = true, modifier = Modifier.fillMaxWidth()) }
        item {
            Pill(color = Theme.accent, onClick = dismiss) {
                T("Dismiss", size = 14, color = Theme.onAccent, bold = true, center = true, modifier = Modifier.fillMaxWidth())
            }
        }
    }
}
