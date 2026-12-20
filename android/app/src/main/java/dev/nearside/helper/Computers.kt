package dev.nearside.helper

import android.net.LocalSocket
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.io.Writer
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

/**
 * The computers using the phone, and what goes to which. One at a time, or several at once when
 * the phone is shared: a phone-wide setting, stored here, that any connected computer may change.
 *
 * Shared things (clipboard, notifications, texts, status, calls) go to every computer; a reply
 * goes only to the computer that asked. Messages from a computer reach the app with "from" (its
 * id), and the app answers with "to". Each computer mutes notification apps for itself: the app
 * gets the apps every computer mutes, and the rest are filtered here per computer. What a
 * computer joining others missed is sent to it from what passed through here.
 */
object Computers {
    class Computer(
        val id: String,
        val name: String,
        /** "mac" or "pc": the phone's wording. */
        val kind: String,
        val token: String,
        val socket: LocalSocket,
        val writer: Writer,
    ) {
        /** Apps whose notifications it doesn't want (its "notif-filter"). */
        @Volatile var muted: Set<String> = emptySet()
        /** It joined others: what it missed is sent once its filter is known. */
        @Volatile var catchUpPending = false
        @Volatile var watchesPhotos = false
        /** It shows what's playing on the phone ("media-watch"). */
        @Volatile var watchesMedia = false
    }

    val all = CopyOnWriteArrayList<Computer>()
    private val io = Executors.newSingleThreadExecutor()
    private val timer = Executors.newSingleThreadScheduledExecutor { Thread(it, "computers").apply { isDaemon = true } }

    // MARK: The phone-wide switch

    private val sharedFile = File("/data/local/tmp/nearside-macs/shared")

    /** Several computers at once (true), or one at a time. Kept on the phone for all of them. */
    @Volatile var shared: Boolean = runCatching { sharedFile.readText().trim() == "1" }.getOrDefault(false)
        private set

    fun setShared(on: Boolean) {
        shared = on
        runCatching {
            sharedFile.parentFile?.mkdirs()
            sharedFile.writeText(if (on) "1" else "0")
        }.onFailure { Log.d("couldn't store the sharing setting: $it") }
        Log.d("the phone is ${if (on) "shared by several computers" else "used by one computer at a time"}")
        broadcast(JSONObject().put("t", "shared").put("on", on))
    }

    /**
     * Sharing is experimental: while it's on, the helper's log says what goes where (counts,
     * kinds and computer names; never what was copied or what a notification says).
     */
    fun trace(line: String) {
        if (shared) Log.d("shared: $line")
    }

    // MARK: Sending

    /** To one computer. A computer that can't be written to is hung up on (its link then ends). */
    fun sendTo(c: Computer, msg: JSONObject) {
        val line = msg.toString()
        io.execute {
            try {
                c.writer.write(line)
                c.writer.write("\n")
                c.writer.flush()
            } catch (_: IOException) {
                runCatching { c.socket.shutdownInput() }
                runCatching { c.socket.close() }
            }
        }
    }

    /** Hangs up on [c] after what's queued for it (and [last], if given). */
    fun hangUp(c: Computer, last: JSONObject? = null) {
        io.execute {
            last?.let { runCatching { c.writer.write("$it\n"); c.writer.flush() } }
            // Shut down first: a close alone doesn't wake its reader thread.
            runCatching { c.socket.shutdownInput() }
            runCatching { c.socket.shutdownOutput() }
            runCatching { c.socket.close() }
        }
    }

    /** To every computer; false when none is connected. */
    fun broadcast(msg: JSONObject): Boolean {
        val targets = all.toList()
        targets.forEach { sendTo(it, msg) }
        return targets.isNotEmpty()
    }

    fun byToken(token: String): Computer? = all.firstOrNull { it.token == token }

    /** Each computer learns which others are connected (their names), for its Settings. */
    fun tellWhoIsConnected() {
        val list = all.toList()
        for (c in list) {
            val others = JSONArray().apply { list.filter { it !== c }.forEach { put(it.name) } }
            sendTo(c, JSONObject().put("t", "computers").put("names", others))
        }
        AppLink.desktopChanged(if (list.size > 1) "computers" else list.firstOrNull()?.kind ?: "mac")
    }

    // MARK: From the app

    /** What passed through: sent again to a computer that joins later or unmutes an app. */
    private val notifications = LinkedHashMap<String, JSONObject>() // key → "notif"; under its lock
    private val icons = HashMap<String, String>() // package → icon, under the notifications lock
    private val calls = LinkedHashMap<String, JSONObject>() // key → "call"; under the notifications lock
    @Volatile private var status: JSONObject? = null

    /** A message from the app: to the computer it names, else to every one that wants it. */
    fun fromApp(msg: JSONObject): Boolean {
        val to = msg.optString("to").takeIf { it.isNotEmpty() }
        if (to != null) msg.remove("to")
        val type = msg.optString("t")
        remember(type, msg)
        val targets = when {
            to != null -> all.filter { it.id == to }
            type == "notif" -> all.filter { msg.optString("pkg") !in it.muted }
            type == "photos" -> all.filter { it.watchesPhotos }
            else -> all.toList()
        }
        targets.forEach { sendTo(it, msg) }
        if (all.size > 1 && (to != null || targets.size != all.size) && type != "photo-thumb" && type != "library-thumb") {
            trace("$type to ${targets.joinToString { it.name }.ifEmpty { "nobody" }}${if (to != null) " (a reply)" else ""}")
        }
        return all.isNotEmpty()
    }

    private fun remember(type: String, msg: JSONObject) {
        when (type) {
            "notif" -> synchronized(notifications) {
                val key = msg.optString("key")
                notifications.remove(key)
                notifications[key] = msg
                msg.optString("icon").takeIf { it.isNotEmpty() }?.let { icons[msg.optString("pkg")] = it }
            }
            "notif-removed" -> synchronized(notifications) { notifications.remove(msg.optString("key")) }
            "notif-active" -> synchronized(notifications) {
                val keys = msg.optJSONArray("keys")?.let { a -> (0 until a.length()).map { a.optString(it) }.toSet() }.orEmpty()
                notifications.keys.retainAll(keys)
            }
            "call" -> synchronized(notifications) { calls[msg.optString("key")] = msg }
            "call-ended" -> synchronized(notifications) { calls.remove(msg.optString("key")) }
            "phone-status" -> status = msg
        }
    }

    /** No computer left: what passed through is the app's to send again when one comes. */
    fun forget() {
        synchronized(notifications) { notifications.clear(); icons.clear(); calls.clear() }
        status = null
    }

    /** A notification as sent again: quietly, with its app's icon (the app sends each icon once). */
    private fun again(msg: JSONObject): JSONObject = JSONObject(msg.toString()).apply {
        put("quiet", true)
        if (optString("icon").isEmpty()) synchronized(notifications) { icons[optString("pkg")] }?.let { put("icon", it) }
    }

    // MARK: Joining

    /** [c] joined computers already connected: what it missed follows once its filter is known. */
    fun joined(c: Computer) {
        c.catchUpPending = true
        timer.schedule({ if (c.catchUpPending) catchUp(c) }, 3, TimeUnit.SECONDS) // no filter came
    }

    private fun catchUp(c: Computer) {
        c.catchUpPending = false
        if (c !in all) return
        val (notes, ongoing) = synchronized(notifications) { notifications.values.toList() to calls.values.toList() }
        val sent = notes.filter { it.optString("pkg") !in c.muted }
        trace("${c.name} joined: sent it ${sent.size} notifications (of ${notes.size}), ${ongoing.size} calls${if (status != null) ", the status" else ""}")
        sent.forEach { sendTo(c, again(it)) }
        sendTo(c, JSONObject().put("t", "notif-active").put("keys", JSONArray().apply { sent.forEach { put(it.optString("key")) } }))
        ongoing.forEach { sendTo(c, it) }
        status?.let { sendTo(c, it) }
        Calls.replayTo { sendTo(c, it) }
    }

    // MARK: From a computer

    /**
     * Computer [c]'s muted apps. The app gets those every computer mutes (it stops sending them,
     * and takes back what it sent); the rest are this computer's own, handled here.
     */
    fun filterChanged(c: Computer, packages: Set<String>) {
        val before = c.muted
        val sharedBefore = everyoneMutes()
        c.muted = packages
        val sharedNow = everyoneMutes()
        AppLink.deliver(JSONObject().put("t", "notif-filter").put("muted", JSONArray(sharedNow.toList())))
        if (c.catchUpPending) return catchUp(c)
        val cached = synchronized(notifications) { notifications.values.toList() }
        // Newly muted here, still wanted elsewhere (the app keeps sending them): taken back here.
        val gone = (packages - before) - sharedNow
        cached.filter { it.optString("pkg") in gone }.forEach {
            sendTo(c, JSONObject().put("t", "notif-removed").put("key", it.optString("key")))
        }
        // Unmuted here, but sent all along for the others: what's showing comes here, quietly.
        val back = (before - packages) - sharedBefore
        cached.filter { it.optString("pkg") in back }.forEach { sendTo(c, again(it)) }
        if (gone.isNotEmpty() || back.isNotEmpty() || sharedNow != sharedBefore) {
            trace("${c.name} mutes ${packages.size} apps (${sharedNow.size} muted by all): took back ${gone.size} apps' notifications, sent ${back.size} apps' again")
        }
    }

    /** The computers left changed: the apps every one of them mutes may have too. */
    fun refilter() {
        if (all.isEmpty()) return
        AppLink.deliver(JSONObject().put("t", "notif-filter").put("muted", JSONArray(everyoneMutes().toList())))
    }

    private fun everyoneMutes(): Set<String> =
        all.map { it.muted }.reduceOrNull { a, b -> a intersect b } ?: emptySet()

    /** The app watches photos while any computer wants them. */
    fun photosWatch(c: Computer, on: Boolean) {
        c.watchesPhotos = on
        trace("${c.name} ${if (on) "watches" else "stopped watching"} photos (${all.count { it.watchesPhotos }} watching)")
        if (on) AppLink.deliver(JSONObject().put("t", "photos-watch").put("on", true).put("from", c.id))
        else if (all.none { it.watchesPhotos }) AppLink.deliver(JSONObject().put("t", "photos-watch").put("on", false))
    }

    /** [c] left: the photos it watched stop if nobody else does. */
    fun left(c: Computer) {
        if (c.watchesPhotos && all.none { it.watchesPhotos }) AppLink.deliver(JSONObject().put("t", "photos-watch").put("on", false))
        dev.nearside.helper.display.Media.update()
    }

    /**
     * What's playing is watched (by the helper itself) while any computer shows it. One that
     * starts gets the whole state, cover art and all; changes go to every one watching.
     */
    fun mediaWatch(c: Computer, on: Boolean) {
        c.watchesMedia = on
        val media = dev.nearside.helper.display.Media
        media.update()
        if (on) media.snapshot { if (c.watchesMedia && c in all) sendTo(c, it) }
    }

    fun mediaChanged(msg: JSONObject) = all.filter { it.watchesMedia }.forEach { sendTo(it, msg) }
}
