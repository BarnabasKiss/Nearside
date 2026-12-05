package dev.nearside.direct

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.provider.MediaStore
import android.util.Log
import android.webkit.MimeTypeMap
import dev.nearside.feature.background
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.OutputStream
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

/**
 * Files over the direct link (the computer's side is DirectStreams in DirectChannel.swift).
 * - "file-get" {path, stream}: the file's pieces (kind 1 frames), then {"t":"file-end","stream","ok"}.
 *   Only shared storage the app may read anyway (Android checks), or a file staged in [outbox].
 * - "file-put" {stream, name, folder?}, pieces, "file-end": saved in Download/Nearside (or
 *   Pictures/Nearside), answered {"t":"file-put-done","stream","name"} (no name: it failed).
 *   Folder "update" is a newer Nearside app: kept privately, then offered to the user (PhoneUpdate).
 * - "file-pulled" {id}: a computer has the staged file; it goes once every computer it was
 *   offered to has it.
 */
object DirectFiles {
    private const val TAG = "Nearside"
    private const val CHUNK = 256 * 1024
    val types = setOf("file-get", "file-put", "file-end", "file-pulled")
    private val reads = background("direct-files", 2)

    /** A file being received: where it goes (shared storage, or the app's own [file]), its stream open. */
    class Put(val uri: Uri?, val out: OutputStream, val file: File? = null) {
        @Volatile var failed: Throwable? = null
        @Volatile var bytes = 0L
    }

    /** On the session's reader thread, in order with its pieces. */
    fun handle(context: Context, session: DirectServer.Session, msg: JSONObject) {
        val stream = msg.optInt("stream")
        when (msg.optString("t")) {
            "file-get" -> { val path = msg.optString("path"); reads.execute { get(context, session, path, stream) } }
            "file-put" -> start(context, msg.optString("name"), msg.optString("folder"))?.let { session.puts[stream] = it }
                ?: session.send(JSONObject().put("t", "file-put-done").put("stream", stream))
            // "ok" as true or 1: Windows' JSON writes a Bool as a number.
            "file-end" -> session.puts.remove(stream)?.let { finish(context, session, stream, it, msg.optBoolean("ok") || msg.optInt("ok") == 1) }
            "file-pulled" -> pulled(msg.optString("id"))
        }
    }

    fun data(session: DirectServer.Session, stream: Int, bytes: ByteArray) {
        val put = session.puts[stream] ?: return
        if (put.failed == null) runCatching { put.out.write(bytes); put.bytes += bytes.size }.onFailure { put.failed = it }
    }

    /** The session ended: what it was sending is dropped. */
    fun closed(context: Context, session: DirectServer.Session) {
        for (put in session.puts.values) {
            runCatching { put.out.close() }
            put.uri?.let { runCatching { context.contentResolver.delete(it, null, null) } }
            put.file?.delete()
        }
        session.puts.clear()
    }

    // MARK: To the computer

    private fun get(context: Context, session: DirectServer.Session, path: String, stream: Int) {
        val file = readable(context, path)
        val ok = file != null && runCatching {
            FileInputStream(file).use { input ->
                val buffer = ByteArray(CHUNK)
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    if (!session.sendData(stream, buffer, n)) throw java.io.IOException("link closed")
                }
            }
        }.onFailure { Log.i(TAG, "direct: couldn't send a file: ${it.javaClass.simpleName}") }.isSuccess
        session.send(JSONObject().put("t", "file-end").put("stream", stream).put("ok", ok))
    }

    /** Shared storage outside Android/ (where apps keep their own files), or a staged file. */
    private fun readable(context: Context, path: String): File? {
        if (path.startsWith("outbox/")) {
            val id = path.removePrefix("outbox/")
            return if (ID.matches(id)) File(outbox(context), id).takeIf { it.isFile } else null
        }
        val parts = path.split('/')
        val shared = path.startsWith("/sdcard/") || path.startsWith("/storage/emulated/0/")
        if (!shared || parts.any { it == "." || it == ".." } || parts.any { it.equals("Android", ignoreCase = true) }) return null
        return File(path).takeIf { it.isFile }
    }

    private val ID = Regex("[0-9a-f-]{36}")
    private val offered = ConcurrentHashMap<String, Int>()

    private fun outbox(context: Context) = File(context.cacheDir, "outbox").apply { mkdirs() }

    /**
     * Copies a shared file into the outbox for [computers] computers to pull: its id, or null.
     * Files left from before (a computer that never pulled) go after an hour.
     */
    fun stage(context: Context, uri: Uri, computers: Int): String? {
        val dir = outbox(context)
        dir.listFiles()?.filter { System.currentTimeMillis() - it.lastModified() > 3_600_000 }?.forEach { it.delete() }
        val id = UUID.randomUUID().toString()
        val file = File(dir, id)
        return runCatching {
            context.contentResolver.openInputStream(uri)!!.use { input -> file.outputStream().use { input.copyTo(it) } }
            offered[id] = computers
            id
        }.onFailure { file.delete() }.getOrNull()
    }

    private fun pulled(id: String) {
        if (!ID.matches(id)) return
        val left = offered.compute(id) { _, n -> if (n == null || n <= 1) null else n - 1 }
        if (left == null) DirectServer.context?.let { File(outbox(it), id).delete() }
    }

    // MARK: From the computer

    private fun start(context: Context, name: String, folder: String): Put? = runCatching {
        if (folder == "update") {
            val file = File(context.cacheDir, "update.apk")
            return@runCatching Put(null, file.outputStream(), file)
        }
        val safe = name.substringAfterLast('/').trimStart('.').filter { it >= ' ' }.take(200).ifEmpty { "file" }
        val pictures = folder == "Pictures/Nearside"
        val collection = if (pictures) MediaStore.Images.Media.EXTERNAL_CONTENT_URI else MediaStore.Downloads.EXTERNAL_CONTENT_URI
        val type = MimeTypeMap.getSingleton().getMimeTypeFromExtension(safe.substringAfterLast('.', "").lowercase())
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, safe)
            put(MediaStore.MediaColumns.RELATIVE_PATH, if (pictures) "Pictures/Nearside" else "Download/Nearside")
            put(MediaStore.MediaColumns.IS_PENDING, 1)
            if (type != null) put(MediaStore.MediaColumns.MIME_TYPE, type)
        }
        val uri = context.contentResolver.insert(collection, values)!!
        Put(uri, context.contentResolver.openOutputStream(uri)!!)
    }.onFailure { dev.nearside.Trace.note("file-put: can't start saving into ${folder.ifEmpty { "Download/Nearside" }}: $it") }.getOrNull()

    private fun finish(context: Context, session: DirectServer.Session, stream: Int, put: Put, ok: Boolean) {
        val resolver = context.contentResolver
        val closing = runCatching { put.out.close() }
        val closed = closing.isSuccess
        if (!ok || !closed || put.failed != null) dev.nearside.Trace.note("${session.label} file-put stream=$stream failed after ${put.bytes}B: " +
            (put.failed?.toString() ?: closing.exceptionOrNull()?.toString() ?: "the computer couldn't read it"))
        val answer = JSONObject().put("t", "file-put-done").put("stream", stream)
        val file = put.file
        if (file != null) {
            if (ok && closed && put.failed == null && PhoneUpdate.offer(context, file)) answer.put("name", "update") else file.delete()
            session.send(answer)
            return
        }
        val uri = put.uri ?: return
        if (ok && closed && put.failed == null) {
            resolver.update(uri, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
            // Android may have renamed it ("name (1).jpg") next to one of the same name.
            val saved = resolver.query(uri, arrayOf(MediaStore.MediaColumns.DISPLAY_NAME), null, null, null)
                ?.use { c -> if (c.moveToFirst()) c.getString(0) else null }
            answer.put("name", saved ?: "file")
        } else {
            runCatching { resolver.delete(uri, null, null) }
        }
        session.send(answer)
    }
}
