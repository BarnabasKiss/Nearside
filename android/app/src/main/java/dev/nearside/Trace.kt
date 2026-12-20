package dev.nearside

import android.content.Context
import android.util.Log
import org.json.JSONObject
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.concurrent.Executors

/**
 * A line for every message between the phone app and a computer, and for every one dropped on
 * the way (and why): the computer's trace (core/.../MessageTrace.swift) has the same lines, so a
 * feature's path can be followed across both. Only the message's type, request and stream ids,
 * link and size: never what's in it.
 *
 * Kept in the app's own files (trace.log, then trace.1.log; 2 MB each), as Android's log only
 * holds a minute or so on a busy phone. A debug build's can be read with
 * `adb shell run-as dev.nearside.dev cat files/trace.log`.
 */
object Trace {
    private const val TAG = "Nearside"
    private const val MAX = 2_000_000L
    @Volatile private var dir: File? = null
    private val writer = Executors.newSingleThreadExecutor { r -> Thread(r, "trace").apply { isDaemon = true } }
    private val time = SimpleDateFormat("MM-dd HH:mm:ss.SSS", Locale.ROOT)

    /** Where the file goes; until it's set, lines only go to Android's log. */
    fun start(context: Context) {
        if (dir == null) dir = context.applicationContext.filesDir
    }

    /** [link]: "helper" (Wireless debugging) or "direct:<computer>" (the simple setup). */
    fun sent(link: String, msg: JSONObject, bytes: Int) = line("$link → ${summary(msg)} ${bytes}B")
    fun received(link: String, msg: JSONObject, bytes: Int) = line("$link ← ${summary(msg)} ${bytes}B")
    fun dropped(msg: JSONObject, why: String) = line("dropped ${summary(msg)}: $why")
    fun note(text: String) = line(text)

    /**
     * For a bug report a computer asks for: the trace file (its newest 300 KB) and this app's
     * own recent lines in Android's log (apps may read their own). No message content is in
     * either. Blocks; call off the main thread.
     */
    fun dump(): String {
        val folder = dir
        val trace = if (folder == null) "(not started)" else runCatching {
            writer.submit<String> {
                val text = listOf("trace.1.log", "trace.log").map { File(folder, it) }.filter { it.exists() }.joinToString("") { it.readText() }
                text.takeLast(300_000)
            }.get()
        }.getOrElse { "(couldn't read it: ${it.javaClass.simpleName})" }
        val own = runCatching {
            val p = ProcessBuilder("logcat", "-d", "-t", "1500", "--pid=${android.os.Process.myPid()}").redirectErrorStream(true).start()
            p.inputStream.bufferedReader().use { it.readText() }.also { p.waitFor() }
        }.getOrElse { "(couldn't read it: ${it.javaClass.simpleName})" }
        val phone = "${android.os.Build.MANUFACTURER} ${android.os.Build.MODEL}, Android ${android.os.Build.VERSION.RELEASE} (API ${android.os.Build.VERSION.SDK_INT})"
        return "$phone\n-- Message trace --\n$trace\n-- Android's log for the app --\n$own"
    }

    private fun summary(msg: JSONObject): String {
        val parts = mutableListOf(msg.optString("t").ifEmpty { "?" })
        // Not "to" or "from" values beyond a computer id: in some messages those are numbers.
        for (key in listOf("req", "stream")) if (msg.has(key)) parts += "$key=${msg.opt(key)}"
        return parts.joined()
    }

    private fun List<String>.joined() = joinToString(" ")

    private fun line(text: String) {
        Log.i(TAG, text)
        val folder = dir ?: return
        val stamped = "${synchronized(time) { time.format(Date()) }} $text\n"
        writer.execute {
            runCatching {
                val file = File(folder, "trace.log")
                if (file.length() > MAX) file.renameTo(File(folder, "trace.1.log"))
                file.appendText(stamped)
            }
        }
    }
}
