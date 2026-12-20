package dev.nearside

import android.app.Activity
import android.content.Intent
import android.content.res.Configuration
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.view.WindowInsets
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import android.Manifest
import android.os.Build
import android.content.pm.PackageManager
import dev.nearside.direct.DirectKeys
import dev.nearside.direct.DirectServer
import dev.nearside.direct.PendingPairing
import dev.nearside.direct.PhoneUpdate
import dev.nearside.link.HelperConnection

/**
 * The app's one screen: whether the Mac is connected, and a checklist of what Nearside needs,
 * with a button wherever the user has something to do. Follows light and dark mode and keeps
 * clear of the system bars (the app draws edge to edge).
 */
class MainActivity : Activity() {
    private val handler = Handler(Looper.getMainLooper())
    private val refresh = object : Runnable {
        override fun run() {
            render()
            handler.postDelayed(this, 1000)
        }
    }

    private val dark get() = resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK == Configuration.UI_MODE_NIGHT_YES
    private val pageColor get() = if (dark) 0xFF121214.toInt() else 0xFFF2F2F4.toInt()
    private val surface get() = if (dark) 0xFF1E1E22.toInt() else Color.WHITE
    private val ink get() = if (dark) 0xFFF2F2F4.toInt() else 0xFF1C1C1F.toInt()
    private val soft get() = if (dark) 0xFF9E9EA6.toInt() else 0xFF5D5F66.toInt()
    private val divider get() = if (dark) 0xFF2E2E34.toInt() else 0xFFE4E5E8.toInt()

    private lateinit var connection: LinearLayout
    private lateinit var connectionTitle: TextView
    private lateinit var connectionDetail: TextView
    /** Every computer set up with this phone: name, setup, and whether it's connected now. */
    private lateinit var computersTitle: TextView
    private lateinit var computerList: LinearLayout
    private var shownComputers: List<Computer> = emptyList()
    private data class Computer(val name: String, val full: Boolean, val connected: Boolean)
    private lateinit var checklist: LinearLayout
    private lateinit var footer: TextView

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        actionBar?.hide()
        window.statusBarColor = Color.TRANSPARENT
        window.navigationBarColor = Color.TRANSPARENT
        window.decorView.systemUiVisibility = if (dark) 0 else
            View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR or View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR

        val column = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(20), dp(20), dp(20), dp(28))
        }
        column.addView(header())
        connection = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(dp(22), dp(22), dp(22), dp(22)) }
        connectionTitle = text(22f, bold = true)
        connectionDetail = text(15f).apply { setPadding(0, dp(6), 0, 0) }
        connection.addView(connectionTitle)
        connection.addView(connectionDetail)
        column.addView(connection, block(top = 24))
        computersTitle = text(15f, bold = true).apply { text = "Computers"; setTextColor(soft); setPadding(dp(6), 0, 0, dp(8)) }
        column.addView(computersTitle, block(top = 28))
        computerList = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; background = rounded(surface, 22) }
        column.addView(computerList, block())
        column.addView(text(15f, bold = true).apply { text = "Setup"; setTextColor(soft); setPadding(dp(6), 0, 0, dp(8)) }, block(top = 28))
        checklist = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = rounded(surface, 22)
        }
        column.addView(checklist, block())
        // Guides on the website (the same list as the computers' Settings): opened in the browser.
        column.addView(text(15f, bold = true).apply { text = "Guides"; setTextColor(soft); setPadding(dp(6), 0, 0, dp(8)) }, block(top = 28))
        column.addView(guideList(), block())
        footer = text(13f).apply { setTextColor(soft); setPadding(dp(6), 0, dp(6), 0) }
        column.addView(footer, block(top = 20))

        val scroll = ScrollView(this).apply {
            setBackgroundColor(pageColor)
            isFillViewport = true
            addView(column)
            // Edge to edge: keep the content clear of the status and navigation bars.
            setOnApplyWindowInsetsListener { view, insets ->
                val bars = insets.getInsets(WindowInsets.Type.systemBars())
                view.setPadding(bars.left, bars.top, bars.right, bars.bottom)
                insets
            }
            clipToPadding = false
        }
        setContentView(scroll)
    }

    override fun onResume() {
        super.onResume()
        handler.post(refresh)
    }

    override fun onPause() {
        handler.removeCallbacks(refresh)
        super.onPause()
    }

    private fun header() = LinearLayout(this).apply {
        orientation = LinearLayout.HORIZONTAL
        gravity = Gravity.CENTER_VERTICAL
        addView(ImageView(context).apply {
            setImageResource(R.drawable.ic_launcher_foreground)
            background = rounded(0xFF1C1C1F.toInt(), 14)
            if (dark) (background as GradientDrawable).setStroke(dp(1), 0xFF3A3A40.toInt())
            scaleType = ImageView.ScaleType.FIT_CENTER
            setPadding(-dp(6), -dp(6), -dp(6), -dp(6))
            clipToOutline = true
        }, LinearLayout.LayoutParams(dp(52), dp(52)))
        addView(LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), 0, 0, 0)
            addView(text(26f, bold = true).apply { text = applicationInfo.loadLabel(packageManager) })
            addView(text(15f).apply { text = "Your phone, on your ${Desktop.name(this@MainActivity)}"; setTextColor(soft) })
        })
    }

    /** The setup without Wireless debugging: the user allows each part here (nothing grants it over adb). */
    private val simple get() = DirectKeys.isOn(this) && HelperConnection.helper == null

    private fun render() {
        val linked = HelperConnection.helper != null
        val connected = HelperConnection.macConnected
        // Every computer by name: through the helper (Wireless debugging) and directly.
        val computers = computers()
        showComputers(computers)
        val pairing = PendingPairing.current?.takeUnless { it.expired }
        if (pairing != null) {
            connection.background = rounded(surface, 22)
            connectionTitle.text = "Pairing with ${pairing.name}…"
            connectionTitle.setTextColor(ink)
            connectionDetail.text = "Waiting for ${pairing.name} to connect. It takes a few seconds with both on the same Wi-Fi."
            connectionDetail.setTextColor(soft)
        } else if (connected) {
            connection.background = rounded(Brand.BRICK, 22)
            val now = computers.filter { it.connected }
            connectionTitle.text = when (now.size) {
                0 -> "Connected to your ${Desktop.name(this@MainActivity)}"
                1 -> "Connected to ${now[0].name}"
                else -> "Connected to ${now.size} computers"
            }
            connectionTitle.setTextColor(Color.WHITE)
            connectionDetail.text = if (simple) "Your notifications, messages, photos and calls are shared with it. Anything not allowed below stays on the phone."
                else "Your clipboard, notifications, messages and apps are shared with it. There's nothing to do here."
            connectionDetail.setTextColor(0xB8FFFFFF.toInt())
        } else {
            connection.background = rounded(surface, 22)
            connectionTitle.text = "Waiting for your ${Desktop.name(this@MainActivity)}"
            connectionTitle.setTextColor(ink)
            connectionDetail.text = if (simple) "Open Nearside on your ${Desktop.name(this@MainActivity)}, with this phone on the same Wi-Fi. It connects by itself."
                else "Open Nearside on your ${Desktop.name(this@MainActivity)}, with this phone on the same Wi-Fi or plugged in by USB. It connects by itself."
            connectionDetail.setTextColor(soft)
        }
        if (simple) return renderSimple()

        val battery = getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(packageName)
        val wireless = AdbWifi.isEnabled()
        checklist.removeAllViews()
        row("Set up by your ${Desktop.name(this@MainActivity)}", AdbWifi.canWrite(this),
            "Your ${Desktop.name(this@MainActivity)} gave Nearside what it needs.", "Pair with Nearside on your ${Desktop.name(this@MainActivity)} to finish setup.")
        row("Wireless debugging", wireless ?: false,
            "On, so your ${Desktop.name(this@MainActivity)} can reach this phone over Wi-Fi.",
            if (wireless == null) "Shown once your ${Desktop.name(this@MainActivity)} has connected." else "Off. Your ${Desktop.name(this@MainActivity)} reconnects over USB, or turn it on in Developer options.")
        row("Linked to the helper", linked,
            "The helper started by your ${Desktop.name(this@MainActivity)} is running on this phone.", "It starts when your ${Desktop.name(this@MainActivity)} connects.")
        row("Notifications", NotificationMirror.instance != null,
            "Your notifications show on your ${Desktop.name(this@MainActivity)}.", "Allow notification access so they can.",
            action = "Allow" to { startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) })
        // An update a computer sent that hasn't been installed yet (refused, or not now).
        PhoneUpdate.ready(this)?.let { _ ->
            row("Update ready", false, "", PhoneUpdate.HELP, action = "Install" to { PhoneUpdate.install(this) })
        }
        row("Runs in the background", battery,
            "Android won't pause Nearside.", "Android may pause Nearside, and your ${Desktop.name(this@MainActivity)} loses touch with it.",
            action = "Allow" to {
                startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")))
            }, last = true)

        val version = runCatching { packageManager.getPackageInfo(packageName, 0).versionName }.getOrNull() ?: ""
        footer.text = "Last event: ${Status.lastEvent}\nVersion $version"
    }

    /**
     * Every computer set up with this phone: those connected through the helper (Wireless
     * debugging) and directly, and those paired but away. Computers seen through the helper are
     * remembered by name (the app learns of them only while they're connected).
     */
    private fun computers(): List<Computer> {
        val prefs = getSharedPreferences("computers", MODE_PRIVATE)
        val viaHelper = runCatching {
            val list = org.json.JSONArray(HelperConnection.helper!!.computers())
            (0 until list.length()).map { list.getJSONObject(it).optString("name") }.filter { it.isNotEmpty() }
        }.getOrDefault(emptyList())
        val known = prefs.getStringSet("helper", emptySet()).orEmpty()
        if (!known.containsAll(viaHelper)) prefs.edit().putStringSet("helper", known + viaHelper).apply()
        val direct = DirectServer.sessions.map { it.fingerprint }.toSet()
        val all = (known + viaHelper).map { Computer(it, full = true, connected = it in viaHelper) } +
            DirectKeys.paired(this).map { (fingerprint, name) -> Computer(name, full = false, connected = fingerprint in direct) }
        // One row per name: the way it's connected now, if it is.
        return all.groupBy { it.name }.map { (_, same) -> same.firstOrNull { it.connected } ?: same.first() }
            .sortedWith(compareBy({ !it.connected }, { it.name.lowercase() }))
    }

    /** Each guide as a line, title and summary, opening it in the browser. */
    private fun guideList(): LinearLayout {
        val list = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; background = rounded(surface, 22) }
        Guides.all.forEachIndexed { i, guide ->
            val line = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(dp(18), dp(12), dp(16), dp(12))
                isClickable = true
                isFocusable = true
                contentDescription = "${guide.title}. ${guide.summary} Opens in your browser."
                setOnClickListener { startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(guide.url))) }
            }
            line.addView(text(15f, bold = true).apply { text = guide.title })
            line.addView(text(13.5f).apply { text = guide.summary; setTextColor(soft) })
            list.addView(line)
            if (i < Guides.all.size - 1) list.addView(View(this).apply { setBackgroundColor(divider) },
                LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1)).apply { marginStart = dp(18) })
        }
        return list
    }

    /** The computers, each with its setup and a check (connected) or a cross (away); rebuilt only on a change. */
    private fun showComputers(computers: List<Computer>) {
        computersTitle.visibility = if (computers.isEmpty()) View.GONE else View.VISIBLE
        computerList.visibility = computersTitle.visibility
        if (computers == shownComputers) return
        shownComputers = computers
        computerList.removeAllViews()
        computers.forEachIndexed { i, computer ->
            val setup = if (computer.full) "With Wireless debugging" else "Without Wireless debugging"
            val line = LinearLayout(this).apply {
                orientation = LinearLayout.HORIZONTAL
                gravity = Gravity.CENTER_VERTICAL
                setPadding(dp(18), dp(12), dp(16), dp(12))
                contentDescription = "${computer.name}, ${setup.lowercase()}, ${if (computer.connected) "connected" else "not connected right now"}"
            }
            line.addView(ImageView(this).apply { setImageResource(if (computer.connected) R.drawable.ic_status_ok else R.drawable.ic_status_off) },
                LinearLayout.LayoutParams(dp(22), dp(22)))
            line.addView(LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(dp(14), 0, dp(8), 0)
                addView(text(15f, bold = true).apply { text = computer.name })
                addView(text(13.5f).apply {
                    text = if (computer.connected) setup else "$setup. Not connected right now."
                    setTextColor(soft)
                })
            }, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            computerList.addView(line)
            if (i < computers.size - 1) computerList.addView(View(this).apply { setBackgroundColor(divider) },
                LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1)).apply { marginStart = dp(54) })
        }
    }

    private fun renderSimple() {
        val computer = Desktop.name(this)
        val battery = getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(packageName)
        val paired = DirectKeys.paired(this).values
        checklist.removeAllViews()
        row("Paired", paired.isNotEmpty(), "With ${paired.joinToString()}.", "Scan the code your $computer shows to pair.")
        if (PhoneUpdate.ready(this) != null) row("Update ready", false, "", PhoneUpdate.HELP,
            action = "Install" to { PhoneUpdate.install(this) })
        row("Notifications", NotificationMirror.instance != null,
            "Your notifications, calls and what's playing show on your $computer.", "Allow notification access so they can.",
            action = "Allow" to { startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) })
        permissionRow("Messages", listOf(Manifest.permission.READ_SMS, Manifest.permission.SEND_SMS, Manifest.permission.READ_CONTACTS),
            "Read and send texts from your $computer.", "Allow SMS and contacts to text from your $computer.")
        // Photos need Android 13's photo permission (as with Wireless debugging; see PhotoFeed).
        if (Build.VERSION.SDK_INT >= 33) permissionRow("Photos", listOf(Manifest.permission.READ_MEDIA_IMAGES),
            "Your photos and screenshots show on your $computer.", "Allow photos to see them on your $computer.")
        // Calling from the computer needs Wireless debugging; the simple setup shows who and when.
        permissionRow("Contacts and recent calls", listOf(Manifest.permission.READ_PHONE_STATE,
            Manifest.permission.READ_CALL_LOG, Manifest.permission.READ_CONTACTS),
            "Your contacts and recent calls show on your $computer.", "Allow contacts and call log to see them on your $computer.")
        if (Build.VERSION.SDK_INT >= 33) permissionRow("Alerts on this phone", listOf(Manifest.permission.POST_NOTIFICATIONS),
            "Files from your $computer show here when they arrive.", "Allow notifications to hear when files arrive.")
        row("Runs in the background", battery,
            "Android won't pause Nearside.", "Android may pause Nearside, and your $computer loses touch with it.",
            action = "Allow" to {
                startActivity(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")))
            }, last = true)
        val version = runCatching { packageManager.getPackageInfo(packageName, 0).versionName }.getOrNull() ?: ""
        footer.text = "Without Wireless debugging. Get More Features on your $computer adds the rest.\nVersion $version"
    }

    private fun permissionRow(title: String, permissions: List<String>, okText: String, todoText: String) {
        val granted = permissions.all { checkSelfPermission(it) == PackageManager.PERMISSION_GRANTED }
        row(title, granted, okText, todoText, action = "Allow" to { ask(permissions) })
    }

    /** Android's prompt; once it's been declined for good, the app's settings page instead. */
    private fun ask(permissions: List<String>) {
        val prefs = getSharedPreferences("asked", MODE_PRIVATE)
        val missing = permissions.filter { checkSelfPermission(it) != PackageManager.PERMISSION_GRANTED }
        val blocked = missing.all { prefs.getBoolean(it, false) && !shouldShowRequestPermissionRationale(it) }
        if (blocked) {
            startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName")))
            return
        }
        prefs.edit().apply { missing.forEach { putBoolean(it, true) } }.apply()
        requestPermissions(missing.toTypedArray(), 1)
    }

    /** One checklist line: its state, what it means, and a button when there's something to do. */
    private fun row(title: String, ok: Boolean, okText: String, todoText: String,
                    action: Pair<String, () -> Unit>? = null, last: Boolean = false) {
        val line = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(dp(18), dp(16), dp(16), dp(16))
            contentDescription = "$title: ${if (ok) okText else todoText}"
        }
        line.addView(ImageView(this).apply { setImageResource(if (ok) R.drawable.ic_status_ok else R.drawable.ic_status_todo) },
            LinearLayout.LayoutParams(dp(26), dp(26)))
        line.addView(LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(14), 0, dp(8), 0)
            addView(text(16f, bold = true).apply { text = title })
            addView(text(14f).apply { text = if (ok) okText else todoText; setTextColor(soft); setPadding(0, dp(2), 0, 0) })
        }, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        if (!ok && action != null) {
            line.addView(text(14f, bold = true).apply {
                text = action.first
                setTextColor(if (dark) 0xFF141417.toInt() else Color.WHITE)
                background = rounded(if (dark) 0xFFF2F2F4.toInt() else 0xFF1C1C1F.toInt(), 99)
                setPadding(dp(16), dp(8), dp(16), dp(8))
                isClickable = true
                setOnClickListener { action.second() }
            })
        }
        checklist.addView(line)
        if (!last) checklist.addView(View(this).apply { setBackgroundColor(divider) },
            LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1)).apply { marginStart = dp(58) })
    }

    private fun text(size: Float, bold: Boolean = false) = TextView(this).apply {
        textSize = size
        setTextColor(ink)
        setLineSpacing(0f, 1.15f)
        if (bold) typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
    }

    private fun rounded(color: Int, radiusDp: Int) = GradientDrawable().apply {
        setColor(color)
        cornerRadius = dp(radiusDp).toFloat()
    }

    private fun block(top: Int = 0) = LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT)
        .apply { topMargin = dp(top) }

    private fun dp(value: Int) = (value * resources.displayMetrics.density).toInt()
}
