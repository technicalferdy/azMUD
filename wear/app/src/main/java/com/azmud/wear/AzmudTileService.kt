package com.azmud.wear

import android.content.Context
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.wear.protolayout.ActionBuilders
import androidx.wear.protolayout.ColorBuilders.argb
import androidx.wear.protolayout.DimensionBuilders.dp
import androidx.wear.protolayout.DimensionBuilders.expand
import androidx.wear.protolayout.DimensionBuilders.sp
import androidx.wear.protolayout.LayoutElementBuilders
import androidx.wear.protolayout.ModifiersBuilders
import androidx.wear.protolayout.ResourceBuilders
import androidx.wear.protolayout.TimelineBuilders
import androidx.wear.protolayout.TypeBuilders
import androidx.wear.protolayout.expression.DynamicBuilders.DynamicInstant
import androidx.wear.protolayout.expression.DynamicBuilders.DynamicString
import androidx.wear.tiles.RequestBuilders
import androidx.wear.tiles.TileBuilders
import androidx.wear.tiles.TileService
import com.google.android.gms.wearable.Wearable
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import com.google.common.util.concurrent.SettableFuture
import org.json.JSONObject
import java.time.Instant

/**
 * azMUD's tile (swipe from the watch face): the next tick counting down by itself, HP, mana and moves as bars, and what
 * Level Up is doing. Tapping it opens the app. It reads the phone's latest state from the Data Layer, so it is current
 * even while the app is closed.
 */
class AzmudTileService : TileService() {
    companion object {
        private const val RESOURCES = "1"
        private var lastRefresh = 0L

        /** Asks Wear OS to draw the tile again (at most every 20 seconds; the tick counts down without it). */
        fun refresh(context: Context) {
            val now = System.currentTimeMillis()
            if (now - lastRefresh < 20_000) return
            lastRefresh = now
            runCatching { TileService.getUpdater(context).requestUpdate(AzmudTileService::class.java) }
        }
    }

    override fun onTileRequest(requestParams: RequestBuilders.TileRequest): ListenableFuture<TileBuilders.Tile> {
        Theme.restore(applicationContext)
        if (PhoneLink.state.heard) return Futures.immediateFuture(tile(PhoneLink.state))
        // The app is closed: the phone's last state from the Data Layer.
        val future = SettableFuture.create<TileBuilders.Tile>()
        Wearable.getDataClient(this).dataItems
            .addOnSuccessListener { items ->
                var state: PhoneState? = null
                items.forEach { item ->
                    if (item.uri.path == "/azmud/state") item.data?.let { data ->
                        runCatching { JSONObject(String(data, Charsets.UTF_8)) }.getOrNull()?.let { state = parseState(it) }
                    }
                }
                items.release()
                future.set(tile(state))
            }
            .addOnFailureListener { future.set(tile(null)) }
        return future
    }

    override fun onTileResourcesRequest(requestParams: RequestBuilders.ResourcesRequest): ListenableFuture<ResourceBuilders.Resources> =
        Futures.immediateFuture(ResourceBuilders.Resources.Builder().setVersion(RESOURCES).build())

    private fun tile(state: PhoneState?): TileBuilders.Tile =
        TileBuilders.Tile.Builder()
            .setResourcesVersion(RESOURCES)
            .setFreshnessIntervalMillis(5 * 60_000L)
            .setTileTimeline(TimelineBuilders.Timeline.fromLayoutElement(layout(state)))
            .build()

    private fun layout(s: PhoneState?): LayoutElementBuilders.LayoutElement {
        val column = LayoutElementBuilders.Column.Builder()
            .setHorizontalAlignment(LayoutElementBuilders.HORIZONTAL_ALIGN_CENTER)
        if (s == null || !s.heard) {
            column.addContent(text("azMUD", 16f, Theme.accent, bold = true))
            column.addContent(text("Open azMUD on your phone", 12f, Theme.muted))
        } else {
            column.addContent(text("NEXT TICK", 11f, Theme.muted))
            column.addContent(tick(s.tickAt))
            column.addContent(LayoutElementBuilders.Spacer.Builder().setHeight(dp(6f)).build())
            s.gauges.take(3).forEach { g ->
                column.addContent(gauge(Theme.labelOf(g), if (g.max > 0) (g.value / g.max).toFloat() else 0f, Theme.colorOf(g)))
                column.addContent(LayoutElementBuilders.Spacer.Builder().setHeight(dp(4f)).build())
            }
            val levelUp = s.levelUpInfo?.let { "⌃ Level Up: ${it.state.lowercase()}" } ?: if (!s.connected) "Not connected" else null
            levelUp?.let { column.addContent(text(it, 12f, Theme.accent)) }
        }
        val open = ModifiersBuilders.Clickable.Builder()
            .setId("open")
            .setOnClick(
                ActionBuilders.LaunchAction.Builder()
                    .setAndroidActivity(
                        ActionBuilders.AndroidActivity.Builder()
                            .setPackageName(packageName)
                            .setClassName(MainActivity::class.java.name)
                            .build()
                    )
                    .build()
            )
            .build()
        return LayoutElementBuilders.Box.Builder()
            .setWidth(expand())
            .setHeight(expand())
            .setModifiers(ModifiersBuilders.Modifiers.Builder().setClickable(open).build())
            .addContent(column.build())
            .build()
    }

    /** The seconds to the next tick, counted down by the watch itself (no redraw needed), or "–" when not known. */
    private fun tick(tickAt: Long?): LayoutElementBuilders.LayoutElement {
        val style = LayoutElementBuilders.FontStyle.Builder()
            .setSize(sp(40f)).setColor(argb(Theme.text.toArgb())).setWeight(LayoutElementBuilders.FONT_WEIGHT_BOLD).build()
        if (tickAt == null) return LayoutElementBuilders.Text.Builder().setText("–").setFontStyle(style).build()
        val seconds = DynamicInstant.platformTimeWithSecondsPrecision()
            .durationUntil(DynamicInstant.withSecondsPrecision(Instant.ofEpochMilli(tickAt)))
            .toIntSeconds()
        val shown = DynamicString.onCondition(seconds.gt(0)).use(seconds.format().concat(DynamicString.constant("s")))
            .elseUse(DynamicString.constant("now"))
        val fallback = "${((tickAt - System.currentTimeMillis()) / 1000).coerceAtLeast(0)}s"
        return LayoutElementBuilders.Text.Builder()
            .setText(TypeBuilders.StringProp.Builder(fallback).setDynamicValue(shown).build())
            .setLayoutConstraintsForDynamicText(TypeBuilders.StringLayoutConstraint.Builder("000s").build())
            .setFontStyle(style)
            .build()
    }

    /** A gauge: its label and a bar. */
    private fun gauge(label: String, fraction: Float, color: Color): LayoutElementBuilders.LayoutElement {
        val width = 120f
        val filled = (width * fraction.coerceIn(0f, 1f)).coerceAtLeast(1f)
        val bar = LayoutElementBuilders.Box.Builder()
            .setWidth(dp(width)).setHeight(dp(7f))
            .setHorizontalAlignment(LayoutElementBuilders.HORIZONTAL_ALIGN_START)
            .setModifiers(background(Theme.track))
            .addContent(LayoutElementBuilders.Box.Builder().setWidth(dp(filled)).setHeight(dp(7f)).setModifiers(background(color)).build())
            .build()
        return LayoutElementBuilders.Row.Builder()
            .setVerticalAlignment(LayoutElementBuilders.VERTICAL_ALIGN_CENTER)
            .addContent(
                LayoutElementBuilders.Box.Builder().setWidth(dp(28f))
                    .addContent(text(label, 11f, color, bold = true)).build()
            )
            .addContent(bar)
            .build()
    }

    private fun background(color: Color) = ModifiersBuilders.Modifiers.Builder()
        .setBackground(
            ModifiersBuilders.Background.Builder()
                .setColor(argb(color.toArgb()))
                .setCorner(ModifiersBuilders.Corner.Builder().setRadius(dp(4f)).build())
                .build()
        )
        .build()

    private fun text(value: String, size: Float, color: Color, bold: Boolean = false) =
        LayoutElementBuilders.Text.Builder()
            .setText(value)
            .setMaxLines(1)
            .setFontStyle(
                LayoutElementBuilders.FontStyle.Builder()
                    .setSize(sp(size))
                    .setColor(argb(color.toArgb()))
                    .setWeight(if (bold) LayoutElementBuilders.FONT_WEIGHT_BOLD else LayoutElementBuilders.FONT_WEIGHT_NORMAL)
                    .build()
            )
            .build()
}
