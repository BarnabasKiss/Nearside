package dev.nearside.direct

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.util.Log
import dev.nearside.R
import java.io.File

/**
 * Updates of the phone app in the setup without Wireless debugging. A computer sends a newer
 * Nearside (DirectFiles, folder "update"); it's kept only if it's this app (same package, so
 * Android also insists on the same signing key) and newer than the one installed. Android
 * asks the user to confirm, and an app in the background can't show that itself: a
 * notification does, and tapping it opens Android's own install screen.
 */
object PhoneUpdate {
    private const val TAG = "Nearside"
    private const val CHANNEL = "updates"
    private const val NOTIFICATION = 7302

    /** True if [apk] is a newer Nearside and the install has started. */
    fun offer(context: Context, apk: File): Boolean {
        val pm = context.packageManager
        val info = pm.getPackageArchiveInfo(apk.path, 0)
        val installed = runCatching { pm.getPackageInfo(context.packageName, 0).longVersionCode }.getOrDefault(Long.MAX_VALUE)
        if (info == null || info.packageName != context.packageName || info.longVersionCode <= installed) {
            Log.i(TAG, "direct: an update that isn't a newer Nearside was refused")
            return false
        }
        return runCatching {
            val installer = pm.packageInstaller
            val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
                setAppPackageName(context.packageName)
            }
            val id = installer.createSession(params)
            installer.openSession(id).use { session ->
                session.openWrite("nearside.apk", 0, apk.length()).use { out -> apk.inputStream().use { it.copyTo(out) } }
                val status = PendingIntent.getBroadcast(context, id, Intent(context, StatusReceiver::class.java),
                    PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
                session.commit(status.intentSender)
            }
            Log.i(TAG, "direct: update to ${info.longVersionCode} waiting for the user")
            true
        }.onFailure { Log.i(TAG, "direct: couldn't start the update: $it") }.getOrDefault(false).also { apk.delete() }
    }

    /** What the installer says: the confirmation to show, or how it went. */
    class StatusReceiver : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            val manager = context.getSystemService(NotificationManager::class.java)
            when (intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
                PackageInstaller.STATUS_PENDING_USER_ACTION -> {
                    @Suppress("DEPRECATION")
                    val confirm = intent.getParcelableExtra<Intent>(Intent.EXTRA_INTENT) ?: return
                    manager.createNotificationChannel(NotificationChannel(CHANNEL, "Nearside updates", NotificationManager.IMPORTANCE_DEFAULT))
                    val open = PendingIntent.getActivity(context, 0, confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK),
                        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
                    manager.notify(NOTIFICATION, Notification.Builder(context, CHANNEL)
                        .setSmallIcon(R.drawable.ic_notification)
                        .setContentTitle("Update Nearside")
                        .setContentText("Your computer has a newer version. Tap to install it.")
                        .setContentIntent(open)
                        .setAutoCancel(true)
                        .build())
                }
                PackageInstaller.STATUS_SUCCESS -> manager.cancel(NOTIFICATION)
                else -> Log.i(TAG, "direct: update not installed: ${intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE)}")
            }
        }
    }
}
