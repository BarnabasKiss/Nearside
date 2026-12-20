package dev.nearside.feature

import android.content.Context
import org.json.JSONObject
import java.util.concurrent.ExecutorService
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit

/**
 * A feature's part of the phone app: the messages it takes from a computer, and what it does when
 * computers come and go. The computer has the same split (core/Sources/NearsideCore/Features), and
 * the feature ids match its `FeatureID`.
 */
interface PhoneFeature {
    val id: String
    /** The message types ("t") it handles; each type belongs to one feature. */
    val types: Set<String>
    fun handle(context: Context, msg: JSONObject)
    /** A computer connected (true) or the last one left (false). */
    fun computersChanged(context: Context, connected: Boolean) {}
}

/** Routes computers' messages to their features, whatever link they came over. */
object Features {
    private val byType = HashMap<String, PhoneFeature>()
    private val all = ArrayList<PhoneFeature>()

    @Synchronized
    fun register(vararg features: PhoneFeature) {
        for (feature in features) {
            for (type in feature.types) {
                check(byType[type] == null) { "message type $type has two features" }
                byType[type] = feature
            }
            all += feature
        }
    }

    /** True when a feature took it. */
    fun dispatch(context: Context, msg: JSONObject): Boolean {
        val feature = synchronized(this) { byType[msg.optString("t")] } ?: return false
        feature.handle(context, msg)
        return true
    }

    fun computersChanged(context: Context, connected: Boolean) {
        for (feature in synchronized(this) { all.toList() }) feature.computersChanged(context, connected)
    }
}

/**
 * Work off the caller's thread with a bounded number of threads (a thread per request let a burst
 * of requests start dozens). Idle threads end after a minute.
 */
fun background(name: String, threads: Int = 1): ExecutorService =
    ThreadPoolExecutor(threads, threads, 60, TimeUnit.SECONDS, LinkedBlockingQueue()) { r ->
        Thread(r, name).apply { isDaemon = true }
    }.apply { allowCoreThreadTimeOut(true) }

/**
 * The link's protocol version and the features this phone app has, sent in the helper's "hello":
 * a computer turns off any it has that the phone doesn't (an older phone app), rather than
 * sending it messages nothing answers. Ids as the computer's `FeatureID`.
 */
object Protocol {
    const val VERSION = 1
    val features = listOf(
        "notifications", "clipboard", "messages", "calls", "dialer", "callAudio", "nowPlaying", "recentPhotos", "photoLibrary",
        "files", "transfers", "sharedText", "phoneStatus", "screenshots", "phoneApps", "webcam",
    )

    /** What works over the direct link so far (the setup without Wireless debugging). */
    val direct = listOf(
        "notifications", "clipboard", "messages", "calls", "dialer", "nowPlaying", "recentPhotos", "photoLibrary",
        "transfers", "sharedText", "phoneStatus", "screenshots",
    )
}
