// The phone's media sessions (what's playing), as the shell sees them; the phone app uses the
// same code over the direct link, with its own sessions ([sessionsFrom]).
package dev.nearside.helper.display

import android.annotation.SuppressLint
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.media.MediaMetadata
import android.media.session.MediaController
import android.media.session.MediaSession
import android.media.session.PlaybackState
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.util.Base64
import dev.nearside.helper.FakeContext
import dev.nearside.helper.Log
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream

@SuppressLint("PrivateApi", "DiscouragedPrivateApi")
object Media {
    /** Where the sessions come from: the shell's way by default; the phone app sets its own. */
    var sessionsFrom: () -> List<MediaController> = ::sessions
    var packages: () -> PackageManager = { FakeContext.instance.packageManager }

    /**
     * The active sessions, straight from the media_session service: MediaSessionManager can't be
     * made in app_process (its service registry is only set up in app processes). The shell may
     * read and control any session (MEDIA_CONTENT_CONTROL), as `cmd media_session` does.
     */
    private fun sessions(): List<MediaController> {
        val binder = Class.forName("android.os.ServiceManager").getMethod("getService", String::class.java)
            .invoke(null, "media_session") as IBinder
        val service = Class.forName("android.media.session.ISessionManager\$Stub")
            .getMethod("asInterface", IBinder::class.java).invoke(null, binder)!!
        // (ComponentName, userId), then (…, package) on Android 17. A package narrows the list to
        // that package's own sessions (the shell's: none), so it's left out.
        val getSessions = service.javaClass.methods.first { it.name == "getSessions" }
        val args = arrayOfNulls<Any?>(getSessions.parameterCount).also { it[1] = 0 }
        @Suppress("UNCHECKED_CAST")
        val tokens = getSessions.invoke(service, *args) as List<MediaSession.Token>
        return tokens.map { MediaController(FakeContext.instance, it) }
    }

    // MARK: What's playing, for the computers' Now Playing

    /** Whether any computer wants to know (checked on every change and tick). */
    var wanted: () -> Boolean = { false }
    /** A change for the computers that watch. */
    var onChange: (JSONObject) -> Unit = {}

    private val handler by lazy { Handler(Looper.getMainLooper()) }
    private var watching = false // main looper only, as is everything below
    private var current: MediaController? = null
    private var lastKey: String? = null
    private var lastPos = 0L
    private var lastSentAt = 0L
    private var lastRate = 0f
    private var lastPlaying = false
    private var artId: String? = null // of [art], the encoded cover
    private var art: String? = null
    private var sentArtId: String? = null

    private val callback = object : MediaController.Callback() {
        override fun onPlaybackStateChanged(state: PlaybackState?) = publish()
        override fun onMetadataChanged(metadata: MediaMetadata?) = publish()
        override fun onSessionDestroyed() = recheck()
    }

    /** Every 2 s while watched: another app may have started playing (no listener as the shell). */
    private val tick = object : Runnable {
        override fun run() {
            if (!wanted()) return stop()
            recheck()
            handler.postDelayed(this, 2000)
        }
    }

    /** Starts or stops watching, after the computers' wishes changed. */
    fun update() = handler.post {
        if (wanted() && !watching) {
            watching = true
            Log.d("watching what's playing")
            tick.run()
        } else if (!wanted() && watching) stop()
    }

    private fun stop() {
        handler.removeCallbacks(tick)
        runCatching { current?.unregisterCallback(callback) }
        current = null
        watching = false
        lastKey = null
        Log.d("stopped watching what's playing")
    }

    /**
     * The session to show: the one shown already while it plays or nothing else does, else the
     * one playing, else the most recent with something loaded.
     */
    private fun recheck() {
        val all = runCatching { sessionsFrom() }.getOrDefault(emptyList())
        fun playing(c: MediaController) = c.playbackState?.state == PlaybackState.STATE_PLAYING
        fun loaded(c: MediaController) = !c.metadata?.getString(MediaMetadata.METADATA_KEY_TITLE).isNullOrBlank()
        val same = current?.let { now -> all.firstOrNull { it.sessionToken == now.sessionToken } }
        val pick = same?.takeIf { playing(it) || all.none(::playing) }
            ?: all.firstOrNull(::playing) ?: same?.takeIf(::loaded) ?: all.firstOrNull(::loaded)
        if (pick?.sessionToken != current?.sessionToken) {
            runCatching { current?.unregisterCallback(callback) }
            current = pick
            runCatching { pick?.registerCallback(callback, handler) }
            Log.d("now playing from ${pick?.packageName ?: "nothing"}")
        }
        publish()
    }

    /** What's playing now, sent when more than the position moved (or it jumped). */
    private fun publish() {
        val msg = describe(withArt = false)
        val key = msg.toString().let { s -> JSONObject(s).apply { remove("pos") }.toString() }
        val pos = msg.optLong("pos")
        val expected = lastPos + if (lastPlaying) ((System.currentTimeMillis() - lastSentAt) * lastRate).toLong() else 0
        if (key == lastKey && kotlin.math.abs(pos - expected) < 2000) return
        // The art goes once per change; a computer that starts watching gets it with [snapshot].
        val withArt = if (msg.has("artId") && msg.optString("artId") != sentArtId) {
            describe(withArt = true).also { sentArtId = it.optString("artId") }
        } else msg
        lastKey = key
        lastPos = pos
        lastSentAt = System.currentTimeMillis()
        lastPlaying = msg.optBoolean("playing")
        lastRate = msg.optDouble("rate", 1.0).toFloat()
        if (wanted()) onChange(withArt)
    }

    /** The full state, with the art, for a computer that starts watching. */
    fun snapshot(reply: (JSONObject) -> Unit) = handler.post { if (watching) reply(describe(withArt = true)) }

    private fun describe(withArt: Boolean): JSONObject {
        val none = JSONObject().put("t", "media").put("none", true)
        val c = current ?: return none
        val md = c.metadata ?: return none
        val title = md.getString(MediaMetadata.METADATA_KEY_TITLE)?.takeIf { it.isNotBlank() } ?: return none
        val artist = listOf(MediaMetadata.METADATA_KEY_ARTIST, MediaMetadata.METADATA_KEY_ALBUM_ARTIST)
            .firstNotNullOfOrNull { md.getString(it)?.takeIf(String::isNotBlank) } ?: ""
        val album = md.getString(MediaMetadata.METADATA_KEY_ALBUM) ?: ""
        val state = c.playbackState
        val playing = state?.state == PlaybackState.STATE_PLAYING
        val rate = state?.playbackSpeed?.takeIf { it > 0 } ?: 1f
        // The position now, from where the app last said it was.
        val pos = state?.let {
            if (it.position < 0) 0L
            else it.position + if (playing) ((android.os.SystemClock.elapsedRealtime() - it.lastPositionUpdateTime) * rate).toLong() else 0L
        } ?: 0L
        val actions = state?.actions ?: 0L
        val can = JSONArray()
        if (actions and PlaybackState.ACTION_SKIP_TO_PREVIOUS != 0L) can.put("prev")
        if (actions and PlaybackState.ACTION_SKIP_TO_NEXT != 0L) can.put("next")
        if (actions and PlaybackState.ACTION_SEEK_TO != 0L) can.put("seek")
        val bitmap = listOf(MediaMetadata.METADATA_KEY_ART, MediaMetadata.METADATA_KEY_ALBUM_ART, MediaMetadata.METADATA_KEY_DISPLAY_ICON)
            .firstNotNullOfOrNull { md.getBitmap(it) }
        val id = bitmap?.let { "${c.packageName}|$title|$album|${it.width}x${it.height}".hashCode().toUInt().toString(16) }
        val msg = JSONObject().put("t", "media").put("pkg", c.packageName).put("app", appName(c.packageName))
            .put("title", title).put("artist", artist).put("playing", playing).put("rate", rate.toDouble())
            .put("pos", pos).put("dur", md.getLong(MediaMetadata.METADATA_KEY_DURATION).coerceAtLeast(0)).put("can", can)
        if (id != null) {
            msg.put("artId", id)
            if (withArt) {
                if (id != artId) { art = bitmap.let(::jpeg); artId = id }
                art?.let { msg.put("art", it) }
            }
        }
        return msg
    }

    private fun jpeg(bitmap: Bitmap): String? = runCatching {
        val side = 300
        val scale = minOf(1f, side.toFloat() / maxOf(bitmap.width, bitmap.height))
        val soft = if (bitmap.config == Bitmap.Config.HARDWARE) bitmap.copy(Bitmap.Config.ARGB_8888, false) else bitmap
        val scaled = if (scale < 1f) Bitmap.createScaledBitmap(soft, (soft.width * scale).toInt().coerceAtLeast(1),
            (soft.height * scale).toInt().coerceAtLeast(1), true) else soft
        val bytes = ByteArrayOutputStream().also { scaled.compress(Bitmap.CompressFormat.JPEG, 82, it) }.toByteArray()
        Base64.encodeToString(bytes, Base64.NO_WRAP)
    }.onFailure { Log.d("couldn't read the cover art: $it") }.getOrNull()

    private val names = HashMap<String, String>()
    private fun appName(pkg: String): String = names.getOrPut(pkg) {
        runCatching {
            val pm = packages()
            pm.getApplicationInfo(pkg, 0).loadLabel(pm).toString()
        }.getOrDefault(pkg)
    }

    /** A computer's play, pause, skip or seek, for what's showing. */
    fun command(msg: JSONObject) = handler.post {
        val controls = current?.transportControls ?: return@post
        val playing = current?.playbackState?.state == PlaybackState.STATE_PLAYING
        when (msg.optString("do")) {
            "play" -> controls.play()
            "pause" -> controls.pause()
            "toggle" -> if (playing) controls.pause() else controls.play()
            "next" -> controls.skipToNext()
            "prev" -> controls.skipToPrevious()
            "seek" -> controls.seekTo(msg.optLong("pos").coerceAtLeast(0))
        }
    }

    /** Pauses anything [packages] are playing; true if something was paused. */
    fun pause(packages: Set<String>): Boolean = runCatching {
        if (packages.isEmpty()) return false
        val playing = sessionsFrom().filter { it.packageName in packages && it.playbackState?.state == PlaybackState.STATE_PLAYING }
        playing.forEach { it.transportControls.pause() }
        if (playing.isNotEmpty()) Log.d("paused ${playing.joinToString { it.packageName }} before stopping its sound")
        playing.isNotEmpty()
    }.onFailure { Log.d("couldn't pause media: ${it.cause ?: it}") }.getOrDefault(false)
}
