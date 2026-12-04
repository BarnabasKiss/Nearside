package dev.nearside

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.os.Handler
import android.os.HandlerThread
import android.provider.ContactsContract
import android.provider.Telephony
import android.telephony.SmsManager
import dev.nearside.link.HelperConnection
import org.json.JSONArray
import org.json.JSONObject

/**
 * Texts for the computer's Messages window, over the helper link: SMS, and MMS (pictures and
 * group conversations) to read. RCS chats stay in Google Messages' own private store.
 *   ← {"t":"sms-threads","req"}              → {"t":"sms-threads","req","threads":[…]}
 *        a thread: "thread","address","name","snippet","date","out","unread", and for a group
 *        "group":true,"members":[{"address","name"}] (everyone but you)
 *   ← {"t":"sms-thread","req","thread"}      → {"t":"sms-thread","req","thread","messages":[…]}
 *        an MMS also has "mms":true,"images":[part ids],"other":<other attachments>, and in a
 *        group "from","fromName" (who sent an incoming one)
 *   ← {"t":"sms-send","req","address","text"} → {"t":"sms-sent","req","ok","error"?}  (SMS, one person)
 *   ← {"t":"sms-read","req","thread"}        → {"t":"sms-read","req","thread","updated"}  (seen on the Mac)
 *   ← {"t":"sms-image","req","part"}         → {"t":"sms-image","req","part","jpeg"}  (a preview, ≤ 480 px)
 *   ← {"t":"sms-save","req","part"}          → the full picture goes to the asking computer's
 *        Downloads as a received file; {"t":"sms-saved","req","ok"}
 *   → {"t":"sms-changed"}                    the store changed (new text, read, sent…)
 *   → {"t":"sms-error","req","reason":"permission"}
 * Permissions (READ_SMS, SEND_SMS, READ_CONTACTS) are granted by the Mac over adb, plus the
 * WRITE_SMS app-op: Android silently ignores SMS writes (like marking read) from anything but
 * the default SMS app unless that op is allowed.
 */
object SmsBridge {
    private const val MAX_THREADS = 60
    private const val SCAN = 3000 // newest messages scanned to build the conversation list
    private const val PAGE = 150
    /** MMS ids are their own: offset so a conversation's ids never collide with its SMS ones. */
    private const val MMS_ID_BASE = 1L shl 40
    private val MMS = android.net.Uri.parse("content://mms")
    private val MMS_PART = android.net.Uri.parse("content://mms/part")

    private val worker = HandlerThread("sms").apply { start() }
    private val handler = Handler(worker.looper)
    /** Contact name by the last 8 digits of each number: one query instead of one per thread. */
    private var names: Map<String, String> = emptyMap()
    private var namesLoadedAt = 0L
    @Volatile private var observing = false

    fun handle(context: Context, msg: JSONObject) {
        handler.post {
            val req = msg.opt("req")
            val reply = runCatching {
                if (!allowed(context, Manifest.permission.READ_SMS)) {
                    return@runCatching JSONObject().put("t", "sms-error").put("req", req).put("reason", "permission")
                }
                observe(context)
                when (msg.optString("t")) {
                    "sms-threads" -> JSONObject().put("t", "sms-threads").put("req", req).put("threads", threads(context))
                    "sms-thread" -> {
                        val thread = msg.optLong("thread")
                        JSONObject().put("t", "sms-thread").put("req", req).put("thread", thread)
                            .put("messages", messages(context, thread))
                    }
                    "sms-send" -> send(context, msg.optString("address"), msg.optString("text")).put("req", req)
                    "sms-read" -> {
                        val thread = msg.optLong("thread")
                        JSONObject().put("t", "sms-read").put("req", req).put("thread", thread)
                            .put("updated", markRead(context, thread))
                    }
                    "sms-image" -> {
                        val part = msg.optLong("part")
                        JSONObject().put("t", "sms-image").put("req", req).put("part", part)
                            .apply { preview(context, part)?.let { put("jpeg", it) } }
                    }
                    "sms-save" -> JSONObject().put("t", "sms-saved").put("req", req)
                        .put("ok", save(context, msg.optLong("part"), msg.optString("from")))
                    else -> null
                }
            }.getOrElse { JSONObject().put("t", "sms-error").put("req", req).put("reason", it.message ?: "failed") }
            reply?.let { HelperConnection.reply(msg, it) }
        }
    }

    private fun allowed(context: Context, permission: String) =
        context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED

    /** Newest message per conversation, with unread counts and contact names. */
    private fun threads(context: Context): JSONArray {
        data class Thread(val id: Long, val address: String, val snippet: String, val date: Long, val outgoing: Boolean, var unread: Int)
        val threads = LinkedHashMap<Long, Thread>()
        context.contentResolver.query(
            Telephony.Sms.CONTENT_URI,
            arrayOf(Telephony.Sms.THREAD_ID, Telephony.Sms.ADDRESS, Telephony.Sms.BODY, Telephony.Sms.DATE,
                Telephony.Sms.TYPE, Telephony.Sms.READ),
            null, null, "${Telephony.Sms.DATE} DESC LIMIT $SCAN",
        )?.use { c ->
            while (c.moveToNext()) {
                val id = c.getLong(0)
                val incoming = c.getInt(4) == Telephony.Sms.MESSAGE_TYPE_INBOX
                val unread = incoming && c.getInt(5) == 0
                val existing = threads[id]
                if (existing == null) {
                    if (threads.size >= MAX_THREADS) continue
                    threads[id] = Thread(id, c.getString(1).orEmpty(), c.getString(2).orEmpty(), c.getLong(3), !incoming, if (unread) 1 else 0)
                } else if (unread) {
                    existing.unread++
                }
            }
        }
        // MMS: pictures, and group conversations (a thread may have both kinds).
        val mmsSnippets = HashMap<Long, Long>() // thread → the MMS whose text is its snippet
        runCatching {
            context.contentResolver.query(MMS, arrayOf("_id", "thread_id", "date", "msg_box", "read"),
                null, null, "date DESC LIMIT $SCAN")?.use { c ->
                while (c.moveToNext()) {
                    val id = c.getLong(1)
                    val date = c.getLong(2) * 1000 // seconds, unlike SMS
                    val incoming = c.getInt(3) == 1
                    val unread = incoming && c.getInt(4) == 0
                    val existing = threads[id]
                    if (existing == null) {
                        if (threads.size >= MAX_THREADS) continue
                        threads[id] = Thread(id, "", "", date, !incoming, if (unread) 1 else 0)
                        mmsSnippets[id] = c.getLong(0)
                    } else {
                        if (unread) existing.unread++
                        if (date > existing.date) {
                            threads[id] = existing.copy(date = date, outgoing = !incoming)
                            mmsSnippets[id] = c.getLong(0)
                        }
                    }
                }
            }
        }.onFailure { android.util.Log.w("Nearside", "can't read MMS: $it") }
        val members = recipients(context)
        val snippetParts = parts(context, mmsSnippets.values)
        return JSONArray().apply {
            threads.values.sortedByDescending { it.date }.forEach { t ->
                val people = members[t.id].orEmpty()
                val address = t.address.ifEmpty { people.firstOrNull().orEmpty() }
                val snippet = mmsSnippets[t.id]?.let { mmsSnippet(snippetParts[it].orEmpty()) } ?: t.snippet
                val thread = JSONObject().put("thread", t.id).put("address", address)
                    .put("snippet", snippet.take(200)).put("date", t.date).put("out", t.outgoing).put("unread", t.unread)
                if (people.size > 1) {
                    val list = JSONArray()
                    people.forEach { a -> list.put(JSONObject().put("address", a).apply { name(context, a)?.let { put("name", it) } }) }
                    thread.put("group", true).put("members", list)
                        .put("name", people.joinToString(", ") { a -> name(context, a) ?: a })
                } else {
                    name(context, address)?.let { thread.put("name", it) }
                }
                put(thread)
            }
        }
    }

    /** Each conversation's people (everyone but you), from the phone's own conversation list. */
    private fun recipients(context: Context): Map<Long, List<String>> = runCatching {
        val addresses = HashMap<Long, String>()
        context.contentResolver.query(android.net.Uri.parse("content://mms-sms/canonical-addresses"),
            arrayOf("_id", "address"), null, null, null)?.use { c ->
            while (c.moveToNext()) addresses[c.getLong(0)] = c.getString(1).orEmpty()
        }
        val threads = HashMap<Long, List<String>>()
        context.contentResolver.query(android.net.Uri.parse("content://mms-sms/conversations?simple=true"),
            arrayOf("_id", "recipient_ids"), null, null, null)?.use { c ->
            while (c.moveToNext()) {
                threads[c.getLong(0)] = c.getString(1).orEmpty().split(' ').mapNotNull { it.toLongOrNull()?.let(addresses::get) }
                    .filter { it.isNotBlank() }
            }
        }
        threads
    }.onFailure { android.util.Log.w("Nearside", "can't read the conversations' people: $it") }.getOrDefault(emptyMap())

    /** An MMS in the list: its text, or what it holds. */
    private fun mmsSnippet(parts: List<Part>): String {
        parts.firstNotNullOfOrNull { it.text?.takeIf(String::isNotBlank) }?.let { return it }
        return when {
            parts.any { it.type.startsWith("image/") } -> "Photo"
            parts.any { it.type.startsWith("video/") } -> "Video"
            parts.any { it.type.startsWith("audio/") } -> "Audio"
            else -> "Attachment"
        }
    }

    private data class Part(val id: Long, val type: String, val text: String?)

    private fun parts(context: Context, mms: Long): List<Part> = parts(context, listOf(mms))[mms].orEmpty()

    /** Several MMS's parts in one query (one per message made a picture-heavy conversation slow). */
    private fun parts(context: Context, ids: Collection<Long>): Map<Long, List<Part>> = runCatching {
        val map = HashMap<Long, MutableList<Part>>()
        if (ids.isEmpty()) return emptyMap()
        context.contentResolver.query(MMS_PART, arrayOf("_id", "mid", "ct", "text"),
            "mid IN (${ids.joinToString(",")})", null, "mid, seq")?.use { c ->
            while (c.moveToNext()) {
                map.getOrPut(c.getLong(1)) { ArrayList() }.add(Part(c.getLong(0), c.getString(2).orEmpty().lowercase(), c.getString(3)))
            }
        }
        map
    }.getOrDefault(emptyMap())

    /** Who sent each incoming group MMS, by its id: it never changes, so it's looked up once. */
    private val senders = HashMap<Long, String>()

    /** Who sent an incoming MMS (a group's messages each have their own sender). */
    private fun sender(context: Context, mms: Long): String? = senders[mms] ?: runCatching {
        context.contentResolver.query(android.net.Uri.parse("content://mms/$mms/addr"), arrayOf("address"),
            "type = 137", null, null)?.use { c -> if (c.moveToFirst()) c.getString(0) else null }
    }.getOrNull()?.takeIf { it.isNotBlank() && it != "insert-address-token" }?.also { if (senders.size < 5000) senders[mms] = it }

    /** The newest messages of one conversation, oldest first. */
    private fun messages(context: Context, thread: Long): JSONArray {
        val list = ArrayList<JSONObject>()
        context.contentResolver.query(
            Telephony.Sms.CONTENT_URI,
            arrayOf(Telephony.Sms._ID, Telephony.Sms.BODY, Telephony.Sms.DATE, Telephony.Sms.TYPE),
            "${Telephony.Sms.THREAD_ID} = ?", arrayOf(thread.toString()), "${Telephony.Sms.DATE} DESC LIMIT $PAGE",
        )?.use { c ->
            while (c.moveToNext()) {
                val type = c.getInt(3)
                list.add(JSONObject().put("id", c.getLong(0)).put("body", c.getString(1).orEmpty()).put("date", c.getLong(2))
                    .put("out", type != Telephony.Sms.MESSAGE_TYPE_INBOX)
                    .put("failed", type == Telephony.Sms.MESSAGE_TYPE_FAILED)
                    .put("pending", type == Telephony.Sms.MESSAGE_TYPE_OUTBOX || type == Telephony.Sms.MESSAGE_TYPE_QUEUED))
            }
        }
        runCatching {
            data class Row(val id: Long, val date: Long, val box: Int)
            val rows = ArrayList<Row>()
            context.contentResolver.query(MMS, arrayOf("_id", "date", "msg_box"), "thread_id = ?", arrayOf(thread.toString()),
                "date DESC LIMIT $PAGE")?.use { c -> while (c.moveToNext()) rows.add(Row(c.getLong(0), c.getLong(1), c.getInt(2))) }
            val allParts = parts(context, rows.map { it.id })
            // Senders only matter in a group (one person's conversation is them or you).
            val group = isGroup(context, thread)
            for (row in rows) {
                run {
                    val id = row.id
                    val box = row.box
                    val parts = allParts[id].orEmpty()
                    val text = parts.mapNotNull { it.text?.takeIf { p -> p.isNotBlank() && it.type == "text/plain" } }.joinToString("\n")
                    val images = parts.filter { it.type.startsWith("image/") }
                    val other = parts.count { !it.type.startsWith("image/") && it.type != "text/plain" && it.type != "application/smil" }
                    val message = JSONObject().put("id", MMS_ID_BASE + id).put("mms", true).put("body", text)
                        .put("date", row.date * 1000).put("out", box != 1)
                        .put("failed", box == 5).put("pending", box == 4)
                        .put("images", JSONArray().apply { images.forEach { put(it.id) } })
                    if (other > 0) message.put("other", other)
                    if (box == 1 && group) sender(context, id)?.let { from ->
                        message.put("from", from)
                        name(context, from)?.let { message.put("fromName", it) }
                    }
                    list.add(message)
                }
            }
        }.onFailure { android.util.Log.w("Nearside", "can't read MMS: $it") }
        list.sortByDescending { it.optLong("date") }
        return JSONArray().apply { list.take(PAGE).asReversed().forEach { put(it) } }
    }

    /** Whether a conversation has more than one other person. */
    private fun isGroup(context: Context, thread: Long): Boolean = runCatching {
        context.contentResolver.query(android.net.Uri.parse("content://mms-sms/conversations?simple=true"), arrayOf("recipient_ids"),
            "_id = ?", arrayOf(thread.toString()), null)?.use { c ->
            c.moveToFirst() && c.getString(0).orEmpty().trim().split(' ').count { it.isNotBlank() } > 1
        } ?: false
    }.getOrDefault(false)

    /** A picture's preview (JPEG, base64, at most 480 px): small enough for one message, quick to make. */
    private fun preview(context: Context, part: Long): String? = runCatching {
        val uri = imagePart(context, part) ?: return null
        val bounds = android.graphics.BitmapFactory.Options().apply { inJustDecodeBounds = true }
        context.contentResolver.openInputStream(uri)?.use { android.graphics.BitmapFactory.decodeStream(it, null, bounds) }
        var sample = 1
        while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= 480) sample *= 2
        val bitmap = context.contentResolver.openInputStream(uri)?.use {
            android.graphics.BitmapFactory.decodeStream(it, null, android.graphics.BitmapFactory.Options().apply { inSampleSize = sample })
        } ?: return null
        val scale = minOf(1f, 480f / maxOf(bitmap.width, bitmap.height))
        val scaled = if (scale < 1f) android.graphics.Bitmap.createScaledBitmap(bitmap, (bitmap.width * scale).toInt().coerceAtLeast(1),
            (bitmap.height * scale).toInt().coerceAtLeast(1), true) else bitmap
        val bytes = java.io.ByteArrayOutputStream().also { scaled.compress(android.graphics.Bitmap.CompressFormat.JPEG, 75, it) }.toByteArray()
        android.util.Base64.encodeToString(bytes, android.util.Base64.NO_WRAP)
    }.onFailure { android.util.Log.w("Nearside", "can't read an MMS picture: $it") }.getOrNull()

    /** The full picture to the computer that asked, as a received file (into its Downloads). */
    private fun save(context: Context, part: Long, to: String): Boolean = runCatching {
        val uri = imagePart(context, part) ?: return false
        val type = context.contentResolver.getType(uri) ?: "image/jpeg"
        val ext = android.webkit.MimeTypeMap.getSingleton().getExtensionFromMimeType(type) ?: "jpg"
        val helper = HelperConnection.helper ?: return false
        context.contentResolver.openFileDescriptor(uri, "r")?.use { fd -> helper.sendFileTo("MMS picture $part.$ext", fd, to) } == true
    }.onFailure { android.util.Log.w("Nearside", "can't send an MMS picture: $it") }.getOrDefault(false)

    /** Only a picture in an MMS (the computer names parts by id). */
    private fun imagePart(context: Context, part: Long): android.net.Uri? {
        if (part <= 0) return null
        val type = context.contentResolver.query(MMS_PART, arrayOf("ct"), "_id = ?", arrayOf(part.toString()), null)
            ?.use { c -> if (c.moveToFirst()) c.getString(0) else null } ?: return null
        return if (type.lowercase().startsWith("image/")) android.net.Uri.parse("content://mms/part/$part") else null
    }

    /** Marks a conversation's incoming texts read. Returns how many changed (0 if not allowed). */
    private fun markRead(context: Context, thread: Long): Int {
        val values = android.content.ContentValues().apply {
            put(Telephony.Sms.READ, 1)
            put(Telephony.Sms.SEEN, 1)
        }
        val updated = context.contentResolver.update(
            Telephony.Sms.CONTENT_URI, values,
            "${Telephony.Sms.THREAD_ID} = ? AND ${Telephony.Sms.READ} = 0", arrayOf(thread.toString()),
        )
        val mms = runCatching {
            context.contentResolver.update(MMS, android.content.ContentValues().apply { put("read", 1); put("seen", 1) },
                "thread_id = ? AND read = 0", arrayOf(thread.toString()))
        }.getOrDefault(0)
        android.util.Log.i("Nearside", "marked $updated texts and $mms MMS read")
        if (updated + mms > 0) {
            val address = context.contentResolver.query(
                Telephony.Sms.CONTENT_URI, arrayOf(Telephony.Sms.ADDRESS),
                "${Telephony.Sms.THREAD_ID} = ?", arrayOf(thread.toString()), "${Telephony.Sms.DATE} DESC LIMIT 1",
            )?.use { c -> if (c.moveToFirst()) c.getString(0) else null }
            if (address != null) NotificationMirror.instance?.markConversationRead(name(context, address), address)
        }
        return updated + mms
    }

    /** Sends a text. As a non-default SMS app, Android records it in the conversation itself. */
    private fun send(context: Context, address: String, text: String): JSONObject {
        val result = JSONObject().put("t", "sms-sent")
        if (!allowed(context, Manifest.permission.SEND_SMS)) return result.put("ok", false).put("error", "permission")
        if (address.isBlank() || text.isBlank()) return result.put("ok", false).put("error", "empty")
        val sms = context.getSystemService(SmsManager::class.java)
        val parts = sms.divideMessage(text)
        if (parts.size == 1) sms.sendTextMessage(address, null, text, null, null)
        else sms.sendMultipartTextMessage(address, null, parts, null, null)
        Status.lastEvent = "sent an SMS from your ${Desktop.name(context)}"
        return result.put("ok", true)
    }

    private fun name(context: Context, address: String): String? {
        val key = digitsKey(address) ?: return null
        if (!allowed(context, Manifest.permission.READ_CONTACTS)) return null
        val now = System.currentTimeMillis()
        if (now - namesLoadedAt > 10 * 60_000) {
            names = loadNames(context)
            namesLoadedAt = now
        }
        return names[key]
    }

    private fun loadNames(context: Context): Map<String, String> {
        val map = HashMap<String, String>()
        runCatching {
            context.contentResolver.query(
                ContactsContract.CommonDataKinds.Phone.CONTENT_URI,
                arrayOf(ContactsContract.CommonDataKinds.Phone.NUMBER, ContactsContract.CommonDataKinds.Phone.DISPLAY_NAME),
                null, null, null,
            )?.use { c ->
                while (c.moveToNext()) {
                    val key = digitsKey(c.getString(0).orEmpty()) ?: continue
                    map.putIfAbsent(key, c.getString(1) ?: continue)
                }
            }
        }
        return map
    }

    /** "+45 12 34 56 78" → "12345678"; null for names like "Netflix" or short codes. */
    private fun digitsKey(address: String): String? {
        val digits = address.filter(Char::isDigit)
        return if (digits.length >= 6) digits.takeLast(8) else null
    }

    /** Tell the Mac when anything changes, at most every 500 ms. */
    private fun observe(context: Context) {
        if (observing) return
        observing = true
        val notify = Runnable { HelperConnection.send(JSONObject().put("t", "sms-changed")) }
        // SMS and MMS both live under mms-sms.
        context.contentResolver.registerContentObserver(android.net.Uri.parse("content://mms-sms/"), true, object : ContentObserver(handler) {
            override fun onChange(selfChange: Boolean) {
                if (!HelperConnection.macConnected) return // the Mac reloads when it connects
                handler.removeCallbacks(notify)
                handler.postDelayed(notify, 500)
            }
        })
    }
}
