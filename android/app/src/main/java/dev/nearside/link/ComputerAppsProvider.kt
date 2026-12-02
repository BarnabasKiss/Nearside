package dev.nearside.link

import android.content.ContentProvider
import android.content.ContentValues
import android.content.pm.PackageManager
import android.database.Cursor
import android.net.Uri
import android.os.Bundle
import org.json.JSONArray

/**
 * Tells apps the person allowed (the COMPUTER_APPS permission, granted on the phone) which apps
 * are open in computer windows, so a focus app such as Undertow can show its pause where the app
 * is instead of on the phone. Authority "<package>.computer":
 *   call("apps") → {"apps": [Bundle{"package", "display"}]}: the apps in computer windows now;
 *     the caller's own screens may then show over a window's app without the window closing.
 *   call("close", arg = package, extras = {"display": Int}) → {"ok": Boolean}: ends that app's use
 *     of the window (an app window closes; the app goes back to the phone, behind).
 * Nothing else: no window contents, no other app's data.
 */
class ComputerAppsProvider : ContentProvider() {
    override fun call(method: String, arg: String?, extras: Bundle?): Bundle? {
        val ctx = context ?: return null
        if (ctx.checkCallingPermission(PERMISSION) != PackageManager.PERMISSION_GRANTED) {
            throw SecurityException("needs $PERMISSION")
        }
        val caller = callingPackage ?: return null
        val helper = HelperConnection.helper
        return when (method) {
            "apps" -> {
                val json = helper?.let { runCatching { it.computerApps(caller) }.getOrNull() } ?: "[]"
                val list = JSONArray(json)
                Bundle().apply {
                    putParcelableArrayList("apps", ArrayList((0 until list.length()).map { i ->
                        val app = list.getJSONObject(i)
                        Bundle().apply {
                            putString("package", app.getString("package"))
                            putInt("display", app.getInt("display"))
                        }
                    }))
                }
            }
            "close" -> {
                val pkg = arg ?: return null
                val display = extras?.getInt("display", -1) ?: -1
                val ok = display >= 0 && helper?.let { runCatching { it.closeComputerApp(display, pkg) }.getOrNull() } == true
                Bundle().apply { putBoolean("ok", ok) }
            }
            else -> null
        }
    }

    override fun onCreate() = true
    override fun query(uri: Uri, p: Array<out String>?, s: String?, a: Array<out String>?, o: String?): Cursor? = null
    override fun getType(uri: Uri): String? = null
    override fun insert(uri: Uri, values: ContentValues?): Uri? = null
    override fun delete(uri: Uri, s: String?, a: Array<out String>?) = 0
    override fun update(uri: Uri, v: ContentValues?, s: String?, a: Array<out String>?) = 0

    companion object {
        const val PERMISSION = "${dev.nearside.Ids.PACKAGE}.permission.COMPUTER_APPS"
    }
}
