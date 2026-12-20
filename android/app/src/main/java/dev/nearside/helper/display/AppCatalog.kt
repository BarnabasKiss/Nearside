// The phone's launchable apps for the Mac's launcher: names, when each was last used, and icons.
package dev.nearside.helper.display

import android.app.usage.UsageStatsManager
import android.content.Context
import android.content.Intent
import android.content.ComponentName
import android.content.pm.ActivityInfo
import android.content.pm.ResolveInfo
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.drawable.AdaptiveIconDrawable
import android.graphics.drawable.Drawable
import android.util.DisplayMetrics
import android.util.Base64
import dev.nearside.helper.FakeContext
import dev.nearside.helper.Log
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File

object AppCatalog {
    const val ICON_PX = 192

    private val pm get() = FakeContext.instance.packageManager

    /** Names are kept per `pkg/activity@lastUpdateTime`: reading them all took up to 5.6 s. */
    private val labels = HashMap<String, String>()

    private fun launchable(): List<ResolveInfo> =
        pm.queryIntentActivities(Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER), 0)
            .filter { !dev.nearside.Ids.isNearside(it.activityInfo.packageName) }

    private fun version(pkg: String) = runCatching { pm.getPackageInfo(pkg, 0).lastUpdateTime }.getOrDefault(0L)

    /**
     * The launchable apps by name: `pkg`, `activity`, `label`, `ver` (the package's last update,
     * which also versions its icon) and `used` (when it was last in the foreground, ms; 0 if not
     * in the last 30 days).
     */
    @Synchronized
    fun apps(): JSONObject {
        val used = lastUsed()
        val list = launchable().map { info ->
            val a = info.activityInfo
            val ver = version(a.packageName)
            Triple(info, ver, labels.getOrPut("${a.packageName}/${a.name}@$ver") { info.loadLabel(pm).toString() })
        }.sortedBy { it.third.lowercase() }
        val apps = JSONArray()
        for ((info, ver, label) in list) {
            val a = info.activityInfo
            apps.put(JSONObject().put("pkg", a.packageName).put("activity", a.name).put("label", label)
                .put("ver", ver).put("used", used[a.packageName] ?: 0L))
        }
        return JSONObject().put("t", "display-apps").put("apps", apps).put("statusBarDp", statusBar)
            .put("gestureBarDp", gestureBar)
            .put("screenDp", screenDp()).put("densityDpi", densityDpi())
    }

    /** Last foreground time per package (usage stats; the shell may read them). */
    private fun lastUsed(): Map<String, Long> = runCatching {
        val usm = FakeContext.instance.getSystemService(Context.USAGE_STATS_SERVICE) as UsageStatsManager
        val now = System.currentTimeMillis()
        usm.queryAndAggregateUsageStats(now - 30L * 24 * 3600 * 1000, now)
            .mapValues { it.value.lastTimeUsed }.filterValues { it > 0 }
    }.onFailure { Log.d("usage stats unavailable: ${it.cause ?: it}") }.getOrDefault(emptyMap())

    /**
     * Icons for `pkg/activity` ids, as [ICON_PX] px PNGs (base64). Adaptive icons come full-bleed
     * and unmasked (`adaptive`: true) so the Mac can give them its own rounded-square shape;
     * others come as drawn, transparent around their shape. An app whose icon can't be drawn gets
     * a placeholder: a coloured square with the usual app mark.
     *
     * Some themed icons (Samsung's, #5) crash the process that draws them, beyond any catch. So
     * [IconWorker], a process of its own, draws them: a crash ends only the worker, and that app
     * gets the placeholder from then on, until it updates. Should the worker not start, the
     * helper draws them itself, noting each in [DRAWING] while it's drawn so that the next helper
     * can skip one that crashed it.
     */
    @Synchronized
    fun icons(ids: List<String>): JSONObject {
        val wanted = ids.toSet()
        val apps = launchable().map { it.activityInfo }.filter { "${it.packageName}/${it.name}" in wanted }
            .associateBy { "${it.packageName}/${it.name}" }
        val versions = apps.mapValues { version(it.value.packageName) }
        val toDraw = apps.keys.filter { "$it@${versions[it]}" !in skipped }
        val drawn = IconWorker.draw(toDraw)?.let { result ->
            for (id in result.crashed) skip("$id@${versions[id]}", "it crashed the icon worker")
            result.icons
        } ?: toDraw.associateWith { id ->
            runCatching {
                runCatching { DRAWING.writeText("$id@${versions[id]}") }
                draw(apps.getValue(id))
            }.onFailure { Log.d("icon for $id failed: $it") }.getOrNull()
        }.also { runCatching { DRAWING.delete() } }
        val icons = JSONArray()
        for ((id, a) in apps) {
            val (png, adaptive) = drawn[id] ?: (placeholder(a.packageName) to true)
            icons.put(JSONObject().put("id", id).put("ver", versions[id]).put("adaptive", adaptive)
                .put("png", Base64.encodeToString(png, Base64.NO_WRAP)))
        }
        return JSONObject().put("t", "display-icons").put("icons", icons)
    }

    /** The icon the helper is drawing itself (`pkg/activity@version`), there only meanwhile. */
    private val DRAWING = File("/data/local/tmp/${dev.nearside.Ids.HELPER}-icons/drawing")

    /** Icons that crashed what drew them (`pkg/activity@version`, one a line): placeholders. */
    private val SKIPPED = File("/data/local/tmp/${dev.nearside.Ids.HELPER}-icons/skipped")

    private val skipped: MutableSet<String> by lazy {
        val known = runCatching { SKIPPED.readLines().filter { it.isNotBlank() } }.getOrDefault(emptyList()).toMutableSet()
        SKIPPED.parentFile?.mkdirs()
        if (known.isNotEmpty()) Log.d("icons drawn as placeholders: ${known.joinToString()}")
        known.also { set ->
            runCatching { DRAWING.readText().trim() }.getOrNull()?.takeIf { it.isNotEmpty() }?.let {
                runCatching { DRAWING.delete() }
                set += it
                save(set, it, "the last helper stopped while drawing it")
            }
        }
    }

    private fun skip(key: String, why: String) {
        if (skipped.add(key)) save(skipped, key, why)
    }

    private fun save(set: Set<String>, key: String, why: String) {
        Log.d("the icon of $key: a placeholder from now on, as $why")
        runCatching { SKIPPED.writeText(set.joinToString("\n", postfix = "\n")) }
    }

    /** An app's icon by its `pkg/activity` id (in [IconWorker]). */
    fun draw(id: String): Pair<ByteArray, Boolean> =
        draw(pm.getActivityInfo(ComponentName.unflattenFromString(id) ?: error("not an app: $id"), 0))

    private fun draw(a: ActivityInfo): Pair<ByteArray, Boolean> {
        val drawable = unthemed(a) ?: a.loadIcon(pm)
        val bitmap = Bitmap.createBitmap(ICON_PX, ICON_PX, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        val adaptive = drawable is AdaptiveIconDrawable
        if (drawable is AdaptiveIconDrawable) {
            // The layers are 1.5× the icon, centred; the masked area is the icon's bounds.
            val inset = ICON_PX / 4
            for (layer in listOfNotNull(drawable.background, drawable.foreground)) {
                layer.setBounds(-inset, -inset, ICON_PX + inset, ICON_PX + inset)
                layer.draw(canvas)
            }
        } else {
            drawable.setBounds(0, 0, ICON_PX, ICON_PX)
            drawable.draw(canvas)
        }
        return png(bitmap) to adaptive
    }

    /**
     * The icon as the app itself ships it, read from its resources. The usual way (loadIcon) goes
     * through the phone's icon themes, and on Samsung phones through their themes' own drawing
     * code, which can crash outside a real app (#5); this skips it. Null if the app has no icon
     * resource or it can't be read, and then [draw] asks the usual way.
     */
    private fun unthemed(a: ActivityInfo): Drawable? = runCatching {
        val res = a.iconResource.takeIf { it != 0 } ?: return null
        pm.getResourcesForApplication(a.applicationInfo).getDrawableForDensity(res, DisplayMetrics.DENSITY_XXXHIGH, null)
    }.getOrNull()

    /** Muted colours for placeholders, one per app (by its package), so neighbours differ. */
    private val PLACEHOLDER_COLOURS = intArrayOf(
        0xFF5B6B8C.toInt(), 0xFF6B7F5E.toInt(), 0xFF8C6B5B.toInt(), 0xFF7A5E8C.toInt(),
        0xFF5E7F7F.toInt(), 0xFF8C5E6E.toInt(), 0xFF6E6E6E.toInt(), 0xFF8C7A4F.toInt(),
    )

    /**
     * A full-bleed coloured square with four small rounded squares on it, the usual mark for an
     * app: shaped by the computer like any adaptive icon. No letter: the helper, as the shell
     * user, can't read the system's font list, so drawing text would fail.
     */
    private fun placeholder(pkg: String): ByteArray {
        val bitmap = Bitmap.createBitmap(ICON_PX, ICON_PX, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        canvas.drawColor(PLACEHOLDER_COLOURS[Math.floorMod(pkg.hashCode(), PLACEHOLDER_COLOURS.size)])
        runCatching {
            val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.argb(220, 255, 255, 255) }
            val cell = ICON_PX * 0.15f
            val gap = ICON_PX * 0.06f
            val start = (ICON_PX - 2 * cell - gap) / 2
            for (row in 0..1) for (col in 0..1) {
                val x = start + col * (cell + gap)
                val y = start + row * (cell + gap)
                canvas.drawRoundRect(x, y, x + cell, y + cell, cell * 0.28f, cell * 0.28f, paint)
            }
        }
        return png(bitmap)
    }

    private fun png(bitmap: Bitmap): ByteArray =
        ByteArrayOutputStream().also { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
            .also { bitmap.recycle() }

    /**
     * The phone's status-bar height in dp. Some apps (Instagram) leave that much empty at the top
     * of any window, status bar or not; the Mac crops it off for them.
     */
    val statusBar by lazy { statusBarDp() }

    private fun statusBarDp(): Int {
        val density = android.content.res.Resources.getSystem().displayMetrics.density
        // The real bar, as the window manager has it on the phone's screen (Pixels size it to the
        // camera cutout at runtime: 68 dp on a Pixel 9 Pro, where the resource still says 24).
        val real = SystemBars.phone.top.takeIf { it > 0 }?.let { it / density }
        val resource = runCatching {
            val res = android.content.res.Resources.getSystem()
            res.getDimensionPixelSize(res.getIdentifier("status_bar_height", "dimen", "android")) / density
        }.getOrNull()
        return Math.round(real?.takeIf { it > 0 } ?: resource ?: 0f).also { Log.d("status bar: $it dp (window manager $real, resource $resource)") }
    }

    /** The phone's gesture (navigation) bar in dp: windows hide it, as it's empty on our displays. */
    val gestureBar by lazy {
        val density = android.content.res.Resources.getSystem().displayMetrics.density
        Math.round(SystemBars.phone.bottom / density).also { Log.d("gesture bar: $it dp") }
    }

    /** The phone's screen in dp, "WxH" (portrait): the phone window has its shape. */
    private fun screenDp(): String = runCatching {
        val m = android.util.DisplayMetrics()
        @Suppress("DEPRECATION")
        Hidden.displayManager.getDisplay(android.view.Display.DEFAULT_DISPLAY).getRealMetrics(m)
        val w = minOf(m.widthPixels, m.heightPixels) / m.density
        val h = maxOf(m.widthPixels, m.heightPixels) / m.density
        "${Math.round(w)}x${Math.round(h)}"
    }.getOrDefault("")

    /** The phone's density: windows use it too, so moving an app never changes its density. */
    private fun densityDpi(): Int = runCatching {
        val m = android.util.DisplayMetrics()
        @Suppress("DEPRECATION")
        Hidden.displayManager.getDisplay(android.view.Display.DEFAULT_DISPLAY).getRealMetrics(m)
        m.densityDpi
    }.getOrDefault(0)
}
