package com.azmud.wear

import android.app.PendingIntent
import android.content.ActivityNotFoundException
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import org.json.JSONArray
import java.io.File
import java.net.HttpURLConnection
import java.net.URL
import kotlin.concurrent.thread

/**
 * Updates from the project's GitHub releases, either way round: the watch checks for itself (when the app opens, at
 * most once a day, or Check for Updates on Vitals), or the phone's update card sends the watch a version to install.
 * It downloads the release's azMUD-wear-<version>.apk and hands it to Android's installer, which asks before
 * installing. Android lets the app do that once its "install unknown apps" permission is on.
 */
object Updater {
    private const val REPOSITORY = "technicalferdy/azMUD"

    sealed interface Status {
        data object Idle : Status
        data object Checking : Status
        data object UpToDate : Status
        data class Available(val version: String, val url: String) : Status
        data class Downloading(val version: String, val progress: Float) : Status
        data class NeedsPermission(val version: String, val url: String) : Status
        data class Failed(val message: String) : Status
    }

    var status by mutableStateOf<Status>(Status.Idle)
        private set

    private val main = Handler(Looper.getMainLooper())
    private fun set(s: Status) = main.post { status = s }

    private var phoneOffer: String? = null

    val installed: String get() = BuildConfig.VERSION_NAME

    /** At start: a quiet check, at most once a day. */
    fun checkDaily(context: Context) {
        val prefs = context.getSharedPreferences("updates", Context.MODE_PRIVATE)
        val now = System.currentTimeMillis()
        if (now - prefs.getLong("checked", 0L) < 24 * 60 * 60 * 1000L) return
        prefs.edit().putLong("checked", now).apply()
        check(quiet = true)
    }

    /** Looks for a newer watch app (quiet: says nothing when there is none or GitHub can't be reached). */
    fun check(quiet: Boolean) {
        if (!quiet) set(Status.Checking)
        thread(name = "update-check") {
            try {
                val found = newest()
                set(found?.let { Status.Available(it.first, it.second) } ?: if (quiet) Status.Idle else Status.UpToDate)
            } catch (e: Exception) {
                if (!quiet) set(Status.Failed("GitHub could not be reached."))
            }
        }
    }

    /** The phone sent a version to install: download it and ask, once per version, if it is newer. */
    fun offeredByPhone(context: Context, version: String, url: String) {
        if (phoneOffer == version || !newer(version, installed)) return
        phoneOffer = version
        install(context, version, url)
    }

    fun install(context: Context, version: String, url: String) {
        val app = context.applicationContext
        if (!app.packageManager.canRequestPackageInstalls()) {
            set(Status.NeedsPermission(version, url))
            return
        }
        set(Status.Downloading(version, 0f))
        thread(name = "update-download") {
            try {
                val file = File(app.cacheDir, "update.apk")
                download(url, file) { set(Status.Downloading(version, it)) }
                installApk(app, file)
                set(Status.Idle)
            } catch (e: Exception) {
                set(Status.Failed("The download failed: ${e.message ?: e.javaClass.simpleName}"))
            }
        }
    }

    /** Android's "install unknown apps" switch for azMUD; where a watch has none, how to turn it on from a computer. */
    fun openPermission(context: Context) {
        try {
            context.startActivity(
                Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${context.packageName}"))
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            )
        } catch (e: ActivityNotFoundException) {
            set(Status.Failed("Allow it from a computer: adb shell appops set ${context.packageName} REQUEST_INSTALL_PACKAGES allow"))
        }
    }

    fun dismiss() = set(Status.Idle)

    private fun newest(): Pair<String, String>? {
        val text = get("https://api.github.com/repos/$REPOSITORY/releases?per_page=20")
        val releases = JSONArray(text)
        var best: Pair<String, String>? = null
        for (i in 0 until releases.length()) {
            val release = releases.getJSONObject(i)
            if (release.optBoolean("draft")) continue
            val version = versionOf(release.optString("tag_name")) ?: continue
            if (!newer(version, installed) || best != null && !newer(version, best.first)) continue
            val assets = release.optJSONArray("assets") ?: continue
            for (j in 0 until assets.length()) {
                val asset = assets.getJSONObject(j)
                val name = asset.optString("name")
                if (name.endsWith(".apk", ignoreCase = true) && name.contains("-wear", ignoreCase = true)) {
                    best = version to asset.optString("browser_download_url")
                    break
                }
            }
        }
        return best
    }

    private fun get(url: String): String {
        val connection = URL(url).openConnection() as HttpURLConnection
        connection.setRequestProperty("Accept", "application/vnd.github+json")
        connection.setRequestProperty("User-Agent", "azMUD-wear")
        connection.connectTimeout = 15000
        connection.readTimeout = 30000
        try {
            if (connection.responseCode !in 200..299) throw IllegalStateException("HTTP ${connection.responseCode}")
            return connection.inputStream.bufferedReader().use { it.readText() }
        } finally {
            connection.disconnect()
        }
    }

    private fun download(url: String, file: File, progress: (Float) -> Unit) {
        val connection = URL(url).openConnection() as HttpURLConnection
        connection.setRequestProperty("User-Agent", "azMUD-wear")
        connection.instanceFollowRedirects = true
        connection.connectTimeout = 15000
        connection.readTimeout = 60000
        try {
            if (connection.responseCode !in 200..299) throw IllegalStateException("HTTP ${connection.responseCode}")
            val total = connection.contentLengthLong
            connection.inputStream.use { input ->
                file.outputStream().use { output ->
                    val buffer = ByteArray(64 * 1024)
                    var done = 0L
                    var last = 0f
                    while (true) {
                        val read = input.read(buffer)
                        if (read < 0) break
                        output.write(buffer, 0, read)
                        done += read
                        if (total > 0) {
                            val p = done.toFloat() / total
                            if (p - last >= 0.02f) { last = p; progress(p) }
                        }
                    }
                }
            }
        } finally {
            connection.disconnect()
        }
    }

    private fun installApk(context: Context, file: File) {
        val installer = context.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
        val id = installer.createSession(params)
        installer.openSession(id).use { session ->
            file.inputStream().use { input ->
                session.openWrite("azmud.apk", 0, file.length()).use { output ->
                    input.copyTo(output)
                    session.fsync(output)
                }
            }
            val flags = PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0)
            val intent = PendingIntent.getBroadcast(context, id, Intent(context, InstallResultReceiver::class.java), flags)
            session.commit(intent.intentSender)
        }
    }

    fun failed(message: String) = set(Status.Failed(message))

    /** "v0.3.1" → "0.3.1"; null without numbers. */
    fun versionOf(tag: String): String? =
        tag.trimStart('v', 'V').takeWhile { it.isDigit() || it == '.' }.trim('.').ifEmpty { null }

    /** Whether version a is above b (0.3.10 > 0.3.9). */
    fun newer(a: String, b: String): Boolean {
        val x = a.split('.').map { it.toIntOrNull() ?: 0 }
        val y = b.split('.').map { it.toIntOrNull() ?: 0 }
        for (i in 0 until maxOf(x.size, y.size)) {
            val d = x.getOrElse(i) { 0 } - y.getOrElse(i) { 0 }
            if (d != 0) return d > 0
        }
        return false
    }
}

/** Android's installer reporting back: its confirmation screen to show, or how it went. */
class InstallResultReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        when (intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                val confirm = if (Build.VERSION.SDK_INT >= 33) intent.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java)
                else @Suppress("DEPRECATION") intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)
                confirm?.let { context.startActivity(it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
            }
            PackageInstaller.STATUS_SUCCESS -> Unit
            else -> Updater.failed(intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: "The update was not installed.")
        }
    }
}
