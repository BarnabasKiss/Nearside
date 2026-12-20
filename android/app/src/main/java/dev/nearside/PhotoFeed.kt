package dev.nearside

import android.Manifest
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.graphics.Bitmap
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.provider.MediaStore
import android.util.Base64
import android.util.Size
import dev.nearside.link.HelperConnection
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream

/**
 * The phone's newest photos and screenshots, for the Mac's panel. Only while the Mac asks:
 *   Mac → {"t":"photos-watch","on":true|false}
 *   us  → {"t":"photos","items":[{id,name,path,date,screenshot,w,h,size}]}  (newest 12, again on change)
 *   Mac → {"t":"photos-thumbs","ids":[…]}
 *   us  → {"t":"photo-thumb","id","jpeg"} one per id (Binder messages are limited to about 1 MB)
 * The whole library, a page at a time, for the computer's Photos window (replies to the asker only):
 *   Mac → {"t":"library-page","limit":n,"req":r,"before":{date,id}?}  newest first, before that cursor
 *   us  → {"t":"library-page","req":r,"items":[…],"more":bool,"next":{date,id}}
 *   Mac → {"t":"library-thumbs","ids":[…]}  →  {"t":"library-thumb","id","jpeg"} one per id
 *   Mac → {"t":"library-close"}  drops that computer's thumbnails still to make
 * The Mac pulls a full file itself (adb sync) by its `path` under /sdcard, only when the user
 * takes it. Needs READ_MEDIA_IMAGES, which the Mac grants or revokes with its setting.
 */
object PhotoFeed {
    private const val COUNT = 12
    private const val THUMB_PX = 240

    private const val PAGE_MAX = 200

    private val thread = HandlerThread("photos").apply { start() }
    private val handler = Handler(thread.looper)
    /** The library's thumbnails, apart from its pages, so the next page never waits behind them. */
    private val thumbs = Handler(HandlerThread("library-thumbs").apply { start() }.looper)
    /** Per computer: its queued thumbnails, to drop when its window closes. */
    private val tokens = java.util.concurrent.ConcurrentHashMap<String, Any>()
    private var observer: ContentObserver? = null // on `thread` only

    fun handle(context: Context, msg: JSONObject) = handler.post {
        when (msg.optString("t")) {
            "photos-watch" -> if (msg.optBoolean("on")) watch(context) else stop(context)
            "photos-thumbs" -> {
                val ids = msg.optJSONArray("ids") ?: JSONArray()
                for (i in 0 until minOf(ids.length(), COUNT)) thumbnail(context, ids.optLong(i), msg, "photo-thumb")
            }
            "library-page" -> page(context, msg)
            "library-thumbs" -> {
                val ids = msg.optJSONArray("ids") ?: JSONArray()
                val token = tokens.getOrPut(msg.optString("from")) { Any() }
                for (i in 0 until minOf(ids.length(), PAGE_MAX)) {
                    val id = ids.optLong(i)
                    thumbs.postAtTime({ thumbnail(context, id, msg, "library-thumb") }, token, android.os.SystemClock.uptimeMillis())
                }
            }
            "library-close" -> tokens[msg.optString("from")]?.let { thumbs.removeCallbacksAndMessages(it) }
        }
    }

    /** The Mac went away: stop watching (it asks again when it's back). */
    fun macDisconnected(context: Context) = handler.post { stop(context) }

    private fun watch(context: Context) {
        if (observer == null) {
            observer = object : ContentObserver(handler) {
                override fun onChange(selfChange: Boolean) {
                    // A burst (a photo is inserted, then updated): send once it settles.
                    handler.removeCallbacks(sendLater)
                    handler.postDelayed(sendLater, 700)
                }
            }.also { runCatching { context.contentResolver.registerContentObserver(collection, true, it) } }
            sendLater = Runnable { sendList(context) }
        }
        sendList(context)
    }

    private fun stop(context: Context) {
        observer?.let { runCatching { context.contentResolver.unregisterContentObserver(it) } }
        observer = null
        handler.removeCallbacks(sendLater)
    }

    private var sendLater = Runnable {}

    private val collection: Uri = MediaStore.Images.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)

    private fun allowed(context: Context) =
        context.checkSelfPermission(Manifest.permission.READ_MEDIA_IMAGES) == PackageManager.PERMISSION_GRANTED

    private fun sendList(context: Context) {
        if (!allowed(context)) {
            HelperConnection.send(JSONObject().put("t", "photos").put("denied", true).put("items", JSONArray()))
            return
        }
        val items = JSONArray()
        val args = Bundle().apply {
            putStringArray(android.content.ContentResolver.QUERY_ARG_SORT_COLUMNS, arrayOf(MediaStore.Images.Media.DATE_ADDED))
            putInt(android.content.ContentResolver.QUERY_ARG_SORT_DIRECTION, android.content.ContentResolver.QUERY_SORT_DIRECTION_DESCENDING)
            putInt(android.content.ContentResolver.QUERY_ARG_LIMIT, COUNT)
        }
        runCatching {
            context.contentResolver.query(collection, columns, args, null)?.use { c ->
                while (c.moveToNext()) item(c)?.let { items.put(it) }
            }
        }.onFailure { android.util.Log.i("Nearside", "photos: query failed: $it") }
        HelperConnection.send(JSONObject().put("t", "photos").put("items", items))
    }

    private val columns = arrayOf(
        MediaStore.Images.Media._ID, MediaStore.Images.Media.DISPLAY_NAME, MediaStore.Images.Media.RELATIVE_PATH,
        MediaStore.Images.Media.DATE_ADDED, MediaStore.Images.Media.WIDTH, MediaStore.Images.Media.HEIGHT,
        MediaStore.Images.Media.SIZE,
    )

    /** A row of [columns] as the computer gets it. */
    private fun item(c: android.database.Cursor): JSONObject? {
        val name = c.getString(1) ?: return null
        val folder = c.getString(2) ?: return null
        return JSONObject()
            .put("id", c.getLong(0))
            .put("name", name)
            .put("path", "/sdcard/$folder$name")
            .put("date", c.getLong(3) * 1000)
            .put("screenshot", folder.contains("Screenshots", ignoreCase = true))
            .put("w", c.getInt(4)).put("h", c.getInt(5)).put("size", c.getLong(6))
    }

    /** One page of the library, newest first: after the cursor the last page ended at. */
    private fun page(context: Context, msg: JSONObject) {
        val reply = JSONObject().put("t", "library-page").put("req", msg.optInt("req"))
        if (!allowed(context)) {
            HelperConnection.reply(msg, reply.put("denied", true).put("items", JSONArray()).put("more", false))
            return
        }
        val limit = msg.optInt("limit", 120).coerceIn(1, PAGE_MAX)
        val before = msg.optJSONObject("before")
        val args = Bundle().apply {
            putString(android.content.ContentResolver.QUERY_ARG_SQL_SORT_ORDER,
                "${MediaStore.Images.Media.DATE_ADDED} DESC, ${MediaStore.Images.Media._ID} DESC")
            putInt(android.content.ContentResolver.QUERY_ARG_LIMIT, limit + 1) // one more: is there a next page
            if (before != null) {
                val date = before.optLong("date").toString()
                putString(android.content.ContentResolver.QUERY_ARG_SQL_SELECTION,
                    "${MediaStore.Images.Media.DATE_ADDED} < ? OR (${MediaStore.Images.Media.DATE_ADDED} = ? AND ${MediaStore.Images.Media._ID} < ?)")
                putStringArray(android.content.ContentResolver.QUERY_ARG_SQL_SELECTION_ARGS, arrayOf(date, date, before.optLong("id").toString()))
            }
        }
        val items = JSONArray()
        var more = false
        var next: JSONObject? = null
        runCatching {
            context.contentResolver.query(collection, columns, args, null)?.use { c ->
                var rows = 0
                while (c.moveToNext()) {
                    if (rows == limit) { more = true; break }
                    rows++
                    next = JSONObject().put("date", c.getLong(3)).put("id", c.getLong(0))
                    item(c)?.let { items.put(it) }
                }
            }
        }.onFailure { android.util.Log.i("Nearside", "photos: library page failed: $it") }
        reply.put("items", items).put("more", more)
        next?.let { reply.put("next", it) }
        HelperConnection.reply(msg, reply)
    }

    /** [request]: the computer's ask; the thumbnail goes back to that computer only. */
    private fun thumbnail(context: Context, id: Long, request: JSONObject, type: String) {
        if (!allowed(context)) return
        val jpeg = runCatching {
            val bitmap = context.contentResolver.loadThumbnail(ContentUris.withAppendedId(collection, id), Size(THUMB_PX, THUMB_PX), null)
            ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.JPEG, 80, it) }.toByteArray()
        }.onFailure { android.util.Log.i("Nearside", "photos: no thumbnail for $id: $it") }.getOrNull() ?: return
        if (!HelperConnection.reply(request, JSONObject().put("t", type).put("id", id)
            .put("jpeg", Base64.encodeToString(jpeg, Base64.NO_WRAP)))) {
            android.util.Log.i("Nearside", "photos: thumbnail $id (${jpeg.size} bytes) not sent")
        }
    }
}
