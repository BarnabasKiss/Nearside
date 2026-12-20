package dev.nearside.direct

import android.app.Activity
import android.app.AlertDialog
import android.os.Bundle

/**
 * A computer's pairing link: nearside://pair?s=<secret>&c=<computer key>&n=<name>. Asks first,
 * every time (any app could open this link), then waits ten minutes for that computer to connect
 * and prove it knows the secret.
 */
class PairActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val uri = intent?.data
        val pending = PendingPairing.from(uri?.getQueryParameter("s"), uri?.getQueryParameter("c"), uri?.getQueryParameter("n"))
        if (pending == null) {
            AlertDialog.Builder(this)
                .setTitle("This pairing link doesn't work")
                .setMessage("Scan the code your computer shows again.")
                .setPositiveButton("OK") { _, _ -> finish() }
                .setOnCancelListener { finish() }
                .show()
            return
        }
        AlertDialog.Builder(this)
            .setTitle("Pair with ${pending.name}?")
            .setMessage("${pending.name} will connect to this phone over your Wi-Fi to show your notifications, texts and calls. Pair only if you scanned the code on your own computer a moment ago.")
            .setPositiveButton("Pair") { _, _ ->
                PendingPairing.current = pending
                DirectServer.start(this)
                DirectServer.stopIfUnpaired(applicationContext, pending)
                // What's left to allow on the phone, while the computer finishes pairing.
                startActivity(android.content.Intent(this, dev.nearside.MainActivity::class.java))
                finish()
            }
            .setNegativeButton("Cancel") { _, _ -> finish() }
            .setOnCancelListener { finish() }
            .show()
            // Another app drawing over the dialog can't trick a tap onto Pair.
            .getButton(AlertDialog.BUTTON_POSITIVE).filterTouchesWhenObscured = true
    }
}
