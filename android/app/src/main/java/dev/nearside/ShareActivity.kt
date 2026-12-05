package dev.nearside

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.OpenableColumns
import android.widget.Toast
import dev.nearside.direct.DirectFiles
import dev.nearside.direct.DirectServer
import dev.nearside.link.HelperConnection
import org.json.JSONArray
import org.json.JSONObject

/**
 * "Send to computer" in the share sheet: hands the files (or a link, or some text) to the helper
 * and closes. With several
 * computers connected (the phone is shared), it asks which one first, or all of them.
 */
class ShareActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val uris = sharedUris(intent).filter(::isForeign)
        // A link or some text (from Chrome's Share, say) when there are no files.
        val text = if (uris.isEmpty()) sharedText(intent) else null
        if (uris.isEmpty() && text == null) return done("Nothing to send")
        if (!HelperConnection.macConnected) return done("Your ${Desktop.name(this)} isn't connected")
        // Computers through the helper (Wireless debugging), then those connected directly.
        val viaHelper = runCatching {
            val list = JSONArray(HelperConnection.helper!!.computers())
            (0 until list.length()).map { list.getJSONObject(it).let { c -> c.optString("id") to c.optString("name") } }
        }.getOrDefault(emptyList())
        val computers = viaHelper + DirectServer.sessions.map { it.id to it.name }
        fun go(to: String, name: String?) = if (text != null) sendText(text, to, name) else send(uris, to, name)
        if (computers.size < 2) return go("", null)
        val names = computers.map { it.second } + "All of them"
        AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
            .setTitle(if (text != null || uris.size == 1) "Send to" else "Send ${uris.size} files to")
            .setItems(names.toTypedArray()) { _, which ->
                val chosen = computers.getOrNull(which)
                go(chosen?.first ?: "", chosen?.second)
            }
            .setOnCancelListener { finish() }
            .show()
    }

    /**
     * A link is offered on the computer (a notification with Open); other text goes on its clipboard. The computer
     * decides which (only an http or https link opens); this only picks the words to show.
     */
    private fun sendText(text: String, to: String, name: String?) {
        val where = name ?: "your ${Desktop.name(this)}"
        val msg = JSONObject().put("t", "shared-text").put("text", text)
        if (to.isNotEmpty()) msg.put("to", to)
        val sent = HelperConnection.send(msg) // over whichever link has that computer
        // As SharedText.link on the computer: one link, with at most a title around it.
        val links = Regex("""https?://\S+""", RegexOption.IGNORE_CASE).findAll(text).toList()
        val link = links.size == 1 && text.length - links[0].value.length <= 200
        done(when {
            !sent -> "Couldn't send to $where"
            link -> "Link sent to $where"
            else -> "Copied to $where"
        })
    }

    private fun sharedText(intent: Intent): String? =
        intent.takeIf { it.action == Intent.ACTION_SEND }?.getCharSequenceExtra(Intent.EXTRA_TEXT)
            ?.toString()?.trim()?.takeIf { it.isNotEmpty() }?.take(MAX_TEXT)

    /** Sends to computer [to] (named [name]), or with [to] empty to every connected one. */
    private fun send(uris: List<Uri>, to: String, name: String?) {
        val where = name ?: "your ${Desktop.name(this)}"
        // Computers connected directly pull it from the app; the helper sends to the others.
        val direct = DirectServer.sessions.filter { to.isEmpty() || it.id == to }
        val helper = HelperConnection.helper.takeIf { to.isEmpty() || direct.isEmpty() }
        if (helper == null && direct.isEmpty()) return done("Your ${Desktop.name(this)} isn't connected")
        Thread {
            val sent = uris.count { uri ->
                val file = displayName(uri)
                val viaHelper = helper != null && runCatching {
                    contentResolver.openFileDescriptor(uri, "r")?.use { fd -> helper.sendFileTo(file, fd, to) } == true
                }.onFailure { android.util.Log.w("Nearside", "can't send $uri: $it") }.getOrDefault(false)
                val viaDirect = direct.isNotEmpty() && DirectFiles.stage(this, uri, direct.size)?.let { id ->
                    val offer = JSONObject().put("t", "file-ready").put("id", id).put("path", "outbox/$id").put("name", file)
                    direct.map { it.send(JSONObject(offer.toString())) }.any { it }
                } == true
                viaHelper || viaDirect
            }
            runOnUiThread { report(sent, where) }
        }.start()
    }

    private fun report(sent: Int, where: String) {
        done(when (sent) {
            0 -> "Couldn't send to $where"
            1 -> "Sending to $where…"
            else -> "Sending $sent files to $where…"
        })
    }

    private fun done(message: String) {
        android.util.Log.i("Nearside", "share: $message")
        Toast.makeText(this, message, Toast.LENGTH_SHORT).show()
        finish()
    }

    /**
     * Only content shared *by another app*. A file:// path or one of our own providers would
     * let any app make us read and send Nearside's private files (a confused deputy).
     */
    private fun isForeign(uri: Uri): Boolean {
        if (uri.scheme != "content") return false
        val authority = uri.authority ?: return false
        val owner = runCatching { packageManager.resolveContentProvider(authority, 0)?.packageName }.getOrNull()
        return owner != null && owner != packageName
    }

    @Suppress("DEPRECATION")
    private fun sharedUris(intent: Intent): List<Uri> = when (intent.action) {
        Intent.ACTION_SEND -> listOfNotNull(intent.getParcelableExtra(Intent.EXTRA_STREAM))
        Intent.ACTION_SEND_MULTIPLE -> intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM).orEmpty()
        else -> emptyList()
    }

    private fun displayName(uri: Uri): String =
        runCatching {
            contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
                if (c.moveToFirst()) c.getString(0) else null
            }
        }.getOrNull() ?: uri.lastPathSegment?.substringAfterLast('/') ?: "file"

    private companion object {
        /** Characters of shared text sent at most (a page of it, not a book). */
        const val MAX_TEXT = 100_000
    }
}
