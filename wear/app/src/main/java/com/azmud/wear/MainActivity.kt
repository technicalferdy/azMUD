package com.azmud.wear

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.pager.VerticalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.unit.dp
import androidx.wear.compose.navigation.SwipeDismissableNavHost
import androidx.wear.compose.navigation.composable
import androidx.wear.compose.navigation.rememberSwipeDismissableNavController

/**
 * azMUD on a Galaxy Watch (Wear OS): the phone's azMUD holds the MUD connection and sends the state; this shows it.
 * Swipe up for the pages (Vitals, Chat, Affects, Commands); swipe right to go back.
 */
class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        PhoneLink.start(this)
        Updater.checkDaily(this)
        setContent { App() }
    }

    override fun onResume() {
        super.onResume()
        PhoneLink.hello()
    }

    override fun onDestroy() {
        PhoneLink.stop()
        super.onDestroy()
    }
}

@Composable
private fun App() {
    val nav = rememberSwipeDismissableNavController()
    var window by remember { mutableStateOf("") }
    Box(Modifier.fillMaxSize().background(Theme.background)) {
        SwipeDismissableNavHost(navController = nav, startDestination = "pages") {
            composable("pages") {
                Pages(
                    openWindow = { window = it; nav.navigate("window") },
                    openGroup = { nav.navigate("group") },
                    openUpdate = { nav.navigate("update") },
                )
            }
            composable("window") { WindowScreen(window) { nav.navigate("reply") } }
            composable("reply") { ReplyScreen(window, language = { nav.navigate("language") }, done = { nav.popBackStack() }) }
            composable("language") { LanguageScreen { nav.popBackStack() } }
            composable("group") { GroupScreen() }
            composable("update") { UpdateScreen() }
        }
    }
}

/** The four pages, one above the other, with Wear OS's page dots along the right edge. */
@Composable
private fun Pages(openWindow: (String) -> Unit, openGroup: () -> Unit, openUpdate: () -> Unit) {
    val pager = rememberPagerState { 4 }
    Box(Modifier.fillMaxSize().background(Theme.background)) {
        VerticalPager(state = pager, modifier = Modifier.fillMaxSize()) { page ->
            val active = pager.currentPage == page
            when (page) {
                0 -> VitalsPage(active, openGroup, openUpdate)
                1 -> ChatPage(active, openWindow)
                2 -> AffectsPage(active)
                else -> CommandsPage(active)
            }
        }
        Column(
            Modifier.align(Alignment.CenterEnd).padding(end = 6.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            repeat(4) { i ->
                Box(
                    Modifier.width(5.dp).height(if (i == pager.currentPage) 12.dp else 5.dp)
                        .clip(RoundedCornerShape(3.dp))
                        .background(if (i == pager.currentPage) Theme.text else Theme.muted)
                )
            }
        }
    }
}
