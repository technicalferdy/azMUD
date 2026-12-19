package com.azmud.wear

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.ScrollableState
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.rotary.onRotaryScrollEvent
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import java.text.DateFormat
import java.util.Date

/** Text in the app's colours (Compose's foundation text: no Material theme needed). */
@Composable
fun T(
    text: String,
    size: Int = 14,
    color: Color = Theme.text,
    bold: Boolean = false,
    center: Boolean = false,
    lines: Int = Int.MAX_VALUE,
    modifier: Modifier = Modifier,
) = BasicText(
    text = text,
    modifier = modifier,
    style = TextStyle(
        color = color, fontSize = size.sp, fontWeight = if (bold) FontWeight.Bold else FontWeight.Normal,
        textAlign = if (center) TextAlign.Center else TextAlign.Start,
    ),
    maxLines = lines,
    overflow = TextOverflow.Ellipsis,
)

/** The time along the top, as Wear OS apps show it. */
@Composable
fun Clock() {
    var now by remember { mutableLongStateOf(System.currentTimeMillis()) }
    LaunchedEffect(Unit) {
        while (true) {
            delay(10_000)
            now = System.currentTimeMillis()
        }
    }
    T(DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(now)), size = 13, bold = true, center = true,
        modifier = Modifier.fillMaxWidth())
}

@Composable
fun Title(text: String) = T(text, size = 17, color = Theme.accent, bold = true, center = true, lines = 1,
    modifier = Modifier.fillMaxWidth().padding(bottom = 4.dp))

/** A pill-shaped button or card (Wear OS's chips). */
@Composable
fun Pill(
    modifier: Modifier = Modifier,
    color: Color = Theme.key,
    onClick: (() -> Unit)? = null,
    content: @Composable RowScope.() -> Unit,
) {
    Row(
        modifier = modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(22.dp))
            .background(color)
            .let { if (onClick != null) it.clickable(onClick = onClick) else it }
            .padding(horizontal = 14.dp, vertical = 9.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        content = content,
    )
}

/** A thin bar, full to a fraction. */
@Composable
fun Bar(fraction: Float, color: Color, height: Int = 6, modifier: Modifier = Modifier) {
    Box(modifier.fillMaxWidth().height(height.dp).clip(RoundedCornerShape(height.dp)).background(Theme.track)) {
        Box(Modifier.fillMaxWidth(fraction.coerceIn(0f, 1f)).height(height.dp).clip(RoundedCornerShape(height.dp)).background(color))
    }
}

/** A small count in an accent-coloured circle. */
@Composable
fun Badge(count: Int) {
    Box(Modifier.clip(RoundedCornerShape(10.dp)).background(Theme.accent).padding(horizontal = 6.dp, vertical = 1.dp)) {
        T("$count", size = 11, color = Theme.onAccent, bold = true)
    }
}

/** The bezel (or crown) scrolls a list while its page is the one showing. */
@Composable
fun Modifier.rotary(state: ScrollableState, active: Boolean = true): Modifier {
    val focus = remember { FocusRequester() }
    val scope = rememberCoroutineScope()
    LaunchedEffect(active) { if (active) runCatching { focus.requestFocus() } }
    return this
        .onRotaryScrollEvent {
            scope.launch { state.scrollBy(it.verticalScrollPixels) }
            true
        }
        .focusRequester(focus)
        .focusable()
}

/** A page's column: room for the round screen's edges. */
@Composable
fun Page(content: @Composable () -> Unit) {
    Column(Modifier.fillMaxWidth().background(Theme.background)) { content() }
}

/** A tap without the ripple (rows that are cards already). */
@Composable
fun Modifier.clickableNoRipple(onClick: () -> Unit): Modifier =
    this.clickable(
        interactionSource = remember { androidx.compose.foundation.interaction.MutableInteractionSource() },
        indication = null,
        onClick = onClick,
    )
