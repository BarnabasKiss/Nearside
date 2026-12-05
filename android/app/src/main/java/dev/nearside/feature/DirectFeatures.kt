package dev.nearside.feature

import android.content.ClipData
import android.content.ClipboardManager
import android.content.ComponentName
import android.content.Context
import android.content.pm.PackageManager
import android.media.session.MediaSessionManager
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.telecom.TelecomManager
import android.util.Log
import dev.nearside.NotificationMirror
import dev.nearside.direct.DirectServer
import dev.nearside.helper.display.Media
import org.json.JSONObject

/**
 * What the shell helper does with Wireless debugging, done by the app itself for the setup
 * without it. These messages only ever reach the app over the direct link: with Wireless
 * debugging the helper takes them first.
 */
object DirectFeatures {
    private const val TAG = "Nearside"

    /** Text copied on a computer. Apps may set the clipboard any time (only reading it is limited). */
    object Clipboard : PhoneFeature {
        override val id = "clipboard"
        override val types = setOf("clip")
        override fun handle(context: Context, msg: JSONObject) {
            val text = msg.optString("text")
            Handler(Looper.getMainLooper()).post {
                context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText("Nearside", text))
            }
            // One clipboard for the phone and every computer, as with the helper.
            val from = msg.optString("from")
            val passOn = JSONObject().put("t", "clip").put("text", text).put("ts", msg.optLong("ts", System.currentTimeMillis()))
            DirectServer.sessions.filter { it.id != from }.forEach { it.send(passOn) }
        }
    }

    /**
     * What's playing and its controls: the helper's code ([Media]), with the sessions the app
     * may see because it's a notification listener.
     */
    object NowPlaying : PhoneFeature {
        override val id = "nowPlaying"
        override val types = setOf("media-watch", "media-cmd")
        private val watchers = java.util.concurrent.CopyOnWriteArraySet<String>()
        @Volatile private var set = false

        override fun handle(context: Context, msg: JSONObject) {
            setUp(context)
            when (msg.optString("t")) {
                "media-cmd" -> Media.command(msg)
                "media-watch" -> {
                    val from = msg.optString("from")
                    if (msg.optBoolean("on")) watchers += from else watchers -= from
                    Media.update()
                    if (msg.optBoolean("on")) Media.snapshot { DirectServer.send(it.put("to", from)) }
                }
            }
        }

        override fun computersChanged(context: Context, connected: Boolean) {
            if (connected) return
            watchers.clear()
            if (set) Media.update()
        }

        private fun setUp(context: Context) {
            if (set) return
            set = true
            val app = context.applicationContext
            val listener = ComponentName(app, NotificationMirror::class.java)
            // Empty without notification access (a SecurityException): nothing shows as playing.
            Media.sessionsFrom = { app.getSystemService(MediaSessionManager::class.java).getActiveSessions(listener) }
            Media.packages = { app.packageManager }
            Media.wanted = { DirectServer.sessions.any { it.id in watchers } }
            Media.onChange = { change ->
                DirectServer.sessions.filter { it.id in watchers }.forEach { it.send(JSONObject(change.toString())) }
            }
        }
    }

    /** Calling a number from a computer; needs the phone permission (asked in the setup). */
    fun placeCall(context: Context, msg: JSONObject) {
        val number = dev.nearside.helper.Calls.dialable(msg.optString("number")) ?: return
        if (context.checkSelfPermission(android.Manifest.permission.CALL_PHONE) != PackageManager.PERMISSION_GRANTED) {
            Log.i(TAG, "direct: placing a call needs the phone permission")
            return
        }
        runCatching { context.getSystemService(TelecomManager::class.java).placeCall(Uri.fromParts("tel", number, null), Bundle()) }
            .onFailure { Log.i(TAG, "direct: placing a call failed: $it") }
    }
}
