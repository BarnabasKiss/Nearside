package dev.nearside

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.OpenableColumns
import android.widget.Toast
import dev.nearside.link.HelperConnection
import org.json.JSONArray

/**
 * "Send to computer" in the share sheet: hands the files to the helper and closes. With several
 * computers connected (the phone is shared), it asks which one first, or all of them.
 */
class ShareActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val uris = sharedUris(intent).filter(::isForeign)
        val helper = HelperConnection.helper
        if (uris.isEmpty()) return done("Nothing to send")
        if (helper == null || !HelperConnection.macConnected) return done("Your ${Desktop.name(this)} isn't connected")
        val computers = runCatching {
            val list = JSONArray(helper.computers())
            (0 until list.length()).map { list.getJSONObject(it).let { c -> c.optString("id") to c.optString("name") } }
        }.getOrDefault(emptyList())
        if (computers.size < 2) return send(uris, "", null)
        val names = computers.map { it.second } + "All of them"
        AlertDialog.Builder(this, android.R.style.Theme_DeviceDefault_Dialog_Alert)
            .setTitle(if (uris.size == 1) "Send to" else "Send ${uris.size} files to")
            .setItems(names.toTypedArray()) { _, which ->
                val chosen = computers.getOrNull(which)
                send(uris, chosen?.first ?: "", chosen?.second)
            }
            .setOnCancelListener { finish() }
            .show()
    }

    /** Sends to computer [to] (named [name]), or with [to] empty to every connected one. */
    private fun send(uris: List<Uri>, to: String, name: String?) {
        val helper = HelperConnection.helper ?: return done("Your ${Desktop.name(this)} isn't connected")
        val where = name ?: "your ${Desktop.name(this)}"
        val sent = uris.count { uri ->
            runCatching {
                contentResolver.openFileDescriptor(uri, "r")?.use { fd -> helper.sendFileTo(displayName(uri), fd, to) } == true
            }.onFailure { android.util.Log.w("Nearside", "can't send $uri: $it") }.getOrDefault(false)
        }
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
}
