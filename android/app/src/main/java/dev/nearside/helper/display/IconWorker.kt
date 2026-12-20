// Draws the phone's app icons in a process of its own, so an icon that crashes what draws it (#5)
// ends only this worker, not the helper and every computer's connection with it.
package dev.nearside.helper.display

import android.os.Looper
import android.util.Base64
import dev.nearside.helper.Log
import dev.nearside.helper.Main
import dev.nearside.helper.Workarounds
import org.json.JSONArray
import java.util.concurrent.Executors
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit
import kotlin.system.exitProcess

/**
 * The helper sends a batch as one line, a JSON array of `pkg/activity` ids; the worker answers
 * line by line: `@drawing <id>` before each icon, then `@icon <id> <0|1 adaptive> <png base64>`
 * or `@fail <id>`, and `@done` after the batch. Other lines are its log. It ends when its input
 * does, so it never outlives the helper.
 */
object IconWorker {
    @JvmStatic
    fun main(args: Array<String>) {
        Main.setProcessName("${dev.nearside.Ids.HELPER}-icons")
        Looper.prepareMainLooper()
        Workarounds.apply()
        say("@ready")
        val input = System.`in`.bufferedReader()
        while (true) {
            val ids = JSONArray(input.readLine() ?: break)
            for (i in 0 until ids.length()) {
                val id = ids.getString(i)
                say("@drawing $id")
                runCatching { AppCatalog.draw(id) }
                    .onSuccess { (png, adaptive) -> say("@icon $id ${if (adaptive) 1 else 0} ${Base64.encodeToString(png, Base64.NO_WRAP)}") }
                    .onFailure { say("icon for $id failed: ${it.toString().replace('\n', ' ')}"); say("@fail $id") }
            }
            say("@done")
        }
        exitProcess(0)
    }

    private fun say(line: String) {
        println(line)
        System.out.flush()
    }

    // MARK: The helper's side

    class Result(val icons: Map<String, Pair<ByteArray, Boolean>?>, val crashed: Set<String>)

    private class Running(val process: Process) {
        val lines = LinkedBlockingQueue<String>()
        val input = process.outputStream.bufferedWriter()

        init {
            Thread({
                runCatching { process.inputStream.bufferedReader().forEachLine { lines.put(it) } }
                lines.put(ENDED)
            }, "icon worker").apply { isDaemon = true }.start()
        }
    }

    private const val ENDED = "\u0000ended"
    private var running: Running? = null

    /** Set once the worker couldn't start: the helper draws icons itself from then on. */
    private var unavailable = false

    private val timer = Executors.newSingleThreadScheduledExecutor { Thread(it, "icon worker idle").apply { isDaemon = true } }
    private var idle: ScheduledFuture<*>? = null

    /**
     * Draws `ids` in the worker: each icon, or null for one that failed. An icon that crashed the
     * worker (or kept it busy for 10 s) is in `crashed`; the worker starts again for the rest,
     * twice at most. Null if the worker can't start. Called with AppCatalog's lock held.
     */
    fun draw(ids: List<String>): Result? {
        if (ids.isEmpty()) return Result(emptyMap(), emptySet())
        if (unavailable) return null
        idle?.cancel(false)
        val icons = HashMap<String, Pair<ByteArray, Boolean>?>()
        val crashed = HashSet<String>()
        var restarts = 0
        while (true) {
            val left = ids.filter { it !in icons }
            if (left.isEmpty()) break
            val worker = running ?: start() ?: run { unavailable = icons.isEmpty(); return if (icons.isEmpty()) null else Result(icons, crashed) }
            var current: String? = null
            var alive = runCatching { worker.input.write(JSONArray(left).toString() + "\n"); worker.input.flush() }.isSuccess
            while (alive) {
                val line = worker.lines.poll(10, TimeUnit.SECONDS)
                when {
                    line == null || line == ENDED -> alive = false
                    line == "@done" -> break
                    line.startsWith("@drawing ") -> current = line.removePrefix("@drawing ")
                    line.startsWith("@icon ") -> {
                        val (id, adaptive, png) = line.removePrefix("@icon ").split(' ', limit = 3)
                        icons[id] = runCatching { Base64.decode(png, Base64.NO_WRAP) to (adaptive == "1") }.getOrNull()
                        current = null
                    }
                    line.startsWith("@fail ") -> { icons[line.removePrefix("@fail ")] = null; current = null }
                    else -> Log.d("icon worker: $line")
                }
            }
            if (alive) break
            stop()
            current?.let { icons[it] = null; crashed += it }
            if (current == null || ++restarts > 2) { left.forEach { icons.putIfAbsent(it, null) }; break }
        }
        idle = timer.schedule({ synchronized(AppCatalog) { stop() } }, 60, TimeUnit.SECONDS)
        return Result(icons, crashed)
    }

    private fun start(): Running? {
        val started = System.currentTimeMillis()
        val worker = runCatching {
            Running(ProcessBuilder("/system/bin/app_process", "/", IconWorker::class.java.name).apply {
                environment()["CLASSPATH"] = System.getenv("CLASSPATH") ?: System.getProperty("java.class.path")
                environment().remove("NEARSIDE_TOKEN") // the worker has no use for it
                redirectErrorStream(true)
            }.start())
        }.onFailure { Log.d("icon worker didn't start: $it") }.getOrNull() ?: return null
        while (true) {
            val line = worker.lines.poll(10, TimeUnit.SECONDS)
            when {
                line == "@ready" -> {
                    Log.d("icon worker ready in ${System.currentTimeMillis() - started} ms")
                    running = worker
                    return worker
                }
                line == null || line == ENDED -> {
                    Log.d("icon worker didn't start")
                    worker.process.destroyForcibly()
                    return null
                }
                else -> Log.d("icon worker: $line")
            }
        }
    }

    private fun stop() {
        running?.let { runCatching { it.input.close() }; it.process.destroyForcibly() }
        running = null
    }
}
