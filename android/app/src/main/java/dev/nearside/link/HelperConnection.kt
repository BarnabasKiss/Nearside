package dev.nearside.link

import android.content.Context
import android.os.Binder
import android.os.RemoteException
import dev.nearside.NotificationMirror
import dev.nearside.PhoneStatus
import dev.nearside.Status
import dev.nearside.feature.AppFeatures
import dev.nearside.feature.Features
import org.json.JSONObject

/**
 * The app's side of the link: talk to the Mac through the helper, which relays over the
 * adb tunnel. App features (notifications, SMS, …) send with [send] and receive in [handle].
 */
object HelperConnection {
    const val SHELL_UID = 2000

    @Volatile var helper: IHelper? = null
        private set
    /** A computer is connected: through the helper, or directly (DirectServer). */
    val macConnected get() = helperMacConnected || dev.nearside.direct.DirectServer.hasComputers
    @Volatile private var helperMacConnected = false
    @Volatile private var context: Context? = null

    internal val callback = object : IAppCallback.Stub() {
        override fun onMessage(json: String) {
            if (Binder.getCallingUid() != SHELL_UID) return
            val msg = runCatching { JSONObject(json) }.getOrNull() ?: return
            handle(msg)
        }

        override fun onMacConnectionChanged(connected: Boolean) {
            if (Binder.getCallingUid() != SHELL_UID) return
            helperMacConnected = connected
            val name = context?.let { dev.nearside.Desktop.name(it) } ?: "computer"
            Status.lastEvent = if (connected) "$name connected" else "$name disconnected"
            context?.let { registered; Features.computersChanged(it, connected) }
        }
    }

    internal fun attached(h: IHelper, appContext: Context) {
        context = appContext
        helper = h
        dev.nearside.phone.DroppedFiles.prepare(appContext)
        Status.lastEvent = "linked to helper"
        runCatching {
            h.asBinder().linkToDeath({
                if (helper === h) {
                    helper = null
                    helperMacConnected = false
                    PhoneStatus.macConnectionChanged(appContext, false)
                    Status.lastEvent = "helper stopped"
                }
            }, 0)
        }.onFailure { helper = null } // already dead
        helperMacConnected = runCatching { h.isMacConnected }.getOrDefault(false)
        PhoneStatus.macConnectionChanged(appContext, macConnected)
    }

    /**
     * An answer to [request] from a computer: only to that computer (several may be connected).
     * The helper adds "from" to what a computer sends; "to" sends the answer back to it.
     */
    fun reply(request: JSONObject, msg: JSONObject): Boolean {
        request.optString("from").takeIf { it.isNotEmpty() }?.let { msg.put("to", it) }
        return send(msg)
    }

    /** True when the message reached a connected computer: through the helper, or directly. */
    fun send(msg: JSONObject): Boolean {
        val viaHelper = try {
            helper?.sendToMac(msg.toString()) == true
        } catch (_: RemoteException) {
            false
        }
        // Both: computers on Wireless debugging and on the simple setup can share a phone. A reply
        // ("to") names one computer; the other side finds no such computer and drops it.
        val direct = dev.nearside.direct.DirectServer.send(JSONObject(msg.toString()))
        return viaHelper || direct
    }

    private fun handle(msg: JSONObject) {
        android.util.Log.i("Nearside", "from Mac: ${msg.optString("t")} (mirror ${if (NotificationMirror.instance != null) "on" else "off"})")
        val context = context ?: return
        registered
        Features.dispatch(context, msg)
    }

    /** The app's features, registered on first use (the app has no Application class). */
    private val registered by lazy { AppFeatures.registerAll() }
}
