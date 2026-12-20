package dev.nearside.direct

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.os.IBinder
import android.util.Log
import dev.nearside.R
import dev.nearside.feature.AppFeatures
import dev.nearside.feature.Features
import dev.nearside.feature.Protocol
import org.json.JSONArray
import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.ServerSocket
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.concurrent.CopyOnWriteArrayList
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

/**
 * The setup without Wireless debugging: the phone app itself is what computers connect to.
 *
 * - TLS 1.3 on the local network, advertised over NSD as `_nearside._tcp`. Both sides show a
 *   certificate: the phone's key lives in the Android Keystore (DirectKeys), and a computer is
 *   only taken if its key is one paired here, or the one a pairing link named a moment ago.
 * - Frames: a 4-byte big-endian length, a kind byte (0: a JSON message), then that many bytes.
 *   Anything over [MAX_FRAME] ends the connection.
 * - Runs as a foreground service ("connected device"), only while this setup is in use.
 * - Pairing: the computer proves it knows the link's secret first, bound to both keys; the
 *   phone answers with its own proof. Neither key is trusted before that.
 */
class DirectServer : Service() {
    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        startForeground(NOTIFICATION, notification(this, sessions.size), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        if (server == null) Thread({ serve(applicationContext) }, "direct-server").start()
        return START_STICKY
    }

    override fun onDestroy() {
        runCatching { server?.close() }
        server = null
        nsd?.let { n -> registration?.let { runCatching { n.unregisterService(it) } } }
        registration = null
        sessions.forEach { it.close() }
        super.onDestroy()
    }

    /** One computer's connection. */
    class Session(val socket: SSLSocket, val fingerprint: String, val name: String) {
        val id = fingerprint.take(16)
        private val out = DataOutputStream(socket.outputStream.buffered())
        /** Files it's sending us, by stream (DirectFiles). */
        val puts = java.util.concurrent.ConcurrentHashMap<Int, DirectFiles.Put>()

        val label = "direct:${id.take(8)}"
        /**
         * Everything to this computer is written here, in order: callers are on any thread,
         * the main one included, where Android forbids network writes.
         */
        private val writer = java.util.concurrent.Executors.newSingleThreadExecutor { r -> Thread(r, "direct-writer").apply { isDaemon = true } }
        @Volatile private var open = true

        /** Queued; false once the connection is gone. */
        fun send(msg: JSONObject): Boolean {
            if (!open) { dev.nearside.Trace.dropped(msg, "$label: closed"); return false }
            val bytes = msg.toString().toByteArray()
            return runCatching {
                writer.execute {
                    runCatching {
                        out.writeInt(bytes.size)
                        out.writeByte(0)
                        out.write(bytes)
                        out.flush()
                        dev.nearside.Trace.sent(label, msg, bytes.size)
                    }.onFailure { dev.nearside.Trace.dropped(msg, "$label: ${it.javaClass.simpleName}"); close() }
                }
            }.isSuccess
        }

        /** A piece of a file on [stream] (a kind 1 frame); waits until it's written, as [bytes] is reused. */
        fun sendData(stream: Int, bytes: ByteArray, length: Int): Boolean = open && runCatching {
            writer.submit {
                out.writeInt(length + 4)
                out.writeByte(1)
                out.writeInt(stream)
                out.write(bytes, 0, length)
                out.flush()
            }.get()
        }.onFailure { close() }.isSuccess

        fun close() {
            open = false
            runCatching { socket.close() }
            writer.shutdown()
        }
    }

    companion object {
        private const val TAG = "Nearside"
        private const val NOTIFICATION = 7301
        private const val CHANNEL = "direct"
        const val SERVICE_TYPE = "_nearside._tcp"
        /** Where the server listens unless it's taken: the computer's DirectChannel.port. */
        const val PORT = 47414
        const val MAX_FRAME = 16 * 1024 * 1024
        /** Connections that haven't proven a paired key yet: more wait their turn by being refused. */
        private const val UNVERIFIED = 4
        private val unverified = java.util.concurrent.Semaphore(UNVERIFIED)

        val sessions = CopyOnWriteArrayList<Session>()
        @Volatile private var server: ServerSocket? = null
        private var nsd: NsdManager? = null
        private var registration: NsdManager.RegistrationListener? = null

        val hasComputers get() = sessions.isNotEmpty()
        /** The app's, once the server has started. */
        @Volatile var context: Context? = null
            private set

        fun start(context: Context) {
            DirectKeys.setOn(context, true)
            context.startForegroundService(Intent(context, DirectServer::class.java))
        }

        fun stop(context: Context) {
            DirectKeys.setOn(context, false)
            context.stopService(Intent(context, DirectServer::class.java))
        }

        /** To the computer named by "to", or to all of them. */
        fun send(msg: JSONObject): Boolean {
            val to = msg.optString("to").takeIf { it.isNotEmpty() }
            if (to != null) msg.remove("to")
            val targets = sessions.filter { to == null || it.id == to }
            return targets.map { it.send(msg) }.any { it }
        }

        private fun notification(context: Context, connected: Int): Notification {
            val manager = context.getSystemService(NotificationManager::class.java)
            manager.createNotificationChannel(NotificationChannel(CHANNEL, "Connection to your computer", NotificationManager.IMPORTANCE_MIN))
            val names = sessions.map { it.name }
            return Notification.Builder(context, CHANNEL)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(if (connected > 0) "Connected to ${names.joinToString()}" else "Waiting for your computer")
                .setContentText("Nearside, on this Wi-Fi only")
                .setOngoing(true)
                .build()
        }

        private fun refreshNotification(context: Context) {
            context.getSystemService(NotificationManager::class.java).notify(NOTIFICATION, notification(context, sessions.size))
        }

        private fun serve(context: Context) {
            this.context = context
            dev.nearside.Trace.start(context)
            DirectKeys.ensure()
            val tls = SSLContext.getInstance("TLS").apply {
                val keys = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm()).apply { init(DirectKeys.keyStore(), null) }
                // Any certificate is let through the handshake; the computer's key is checked
                // right after, against the paired ones (or the pending pairing).
                val anyClient = object : X509TrustManager {
                    override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                        if (chain.isNullOrEmpty()) throw java.security.cert.CertificateException("no certificate")
                    }
                    override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = throw java.security.cert.CertificateException()
                    override fun getAcceptedIssuers(): Array<X509Certificate> = arrayOf()
                }
                init(keys.keyManagers, arrayOf(anyClient), SecureRandom())
            }
            fun listen(port: Int): SSLServerSocket {
                val socket = tls.serverSocketFactory.createServerSocket() as SSLServerSocket
                try {
                    socket.reuseAddress = true
                    socket.bind(java.net.InetSocketAddress(port))
                } catch (e: java.io.IOException) {
                    runCatching { socket.close() }
                    throw e
                }
                return socket
            }
            // PORT, so a computer that never sees mDNS (a PC on a cable) can still find the phone
            // by trying its network on it; any free port if something else has it.
            val socket = (runCatching { listen(PORT) }.getOrNull() ?: listen(0)).apply {
                needClientAuth = true
                enabledProtocols = arrayOf("TLSv1.3")
            }
            server = socket
            advertise(context, socket.localPort)
            Log.i(TAG, "direct: listening on ${socket.localPort}")
            while (!socket.isClosed) {
                val client = runCatching { socket.accept() as SSLSocket }.getOrNull() ?: break
                // Anything on the network may connect: only a few at a time until they've proven
                // a paired key, so a flood can't wear the app down.
                if (!unverified.tryAcquire()) {
                    Log.i(TAG, "direct: too many connections proving themselves; refused one")
                    runCatching { client.close() }
                    continue
                }
                Thread({ connection(context, client) }, "direct-client").start()
            }
        }

        /**
         * Pair was tapped, but no computer has paired by the time the link expires: stop
         * listening (nothing on the network should find a phone with nothing paired).
         */
        fun stopIfUnpaired(context: Context, pending: PendingPairing) {
            val wait = (pending.until - System.currentTimeMillis()).coerceAtLeast(0) + 1_000
            android.os.Handler(android.os.Looper.getMainLooper()).postDelayed({
                if (PendingPairing.current === pending) PendingPairing.current = null
                if (DirectKeys.paired(context).isEmpty() && PendingPairing.current == null) {
                    Log.i(TAG, "direct: the pairing expired with nothing paired; stopped listening")
                    stop(context)
                }
            }, wait)
        }

        private fun advertise(context: Context, port: Int) {
            val manager = context.getSystemService(NsdManager::class.java)
            val listener = object : NsdManager.RegistrationListener {
                override fun onServiceRegistered(info: NsdServiceInfo) { Log.i(TAG, "direct: advertised as ${info.serviceName}") }
                override fun onRegistrationFailed(info: NsdServiceInfo, error: Int) { Log.i(TAG, "direct: advertising failed ($error)") }
                override fun onServiceUnregistered(info: NsdServiceInfo) {}
                override fun onUnregistrationFailed(info: NsdServiceInfo, error: Int) {}
            }
            val info = NsdServiceInfo().apply {
                // The fingerprint's start: a paired computer finds its phone by it.
                serviceName = "nearside-${DirectKeys.fingerprint().take(16)}"
                serviceType = SERVICE_TYPE
                setPort(port)
            }
            manager.registerService(info, NsdManager.PROTOCOL_DNS_SD, listener)
            nsd = manager
            registration = listener
        }

        private fun connection(context: Context, socket: SSLSocket) {
            var session: Session? = null
            var proving = true
            fun proven() { if (proving) { proving = false; unverified.release() } }
            try {
                socket.soTimeout = 10_000 // until it's proven itself
                socket.startHandshake()
                val peer = socket.session.peerCertificates.firstOrNull() as? X509Certificate ?: return socket.close()
                val fingerprint = DirectKeys.sha256Hex(peer.publicKey.encoded)
                val input = DataInputStream(socket.inputStream.buffered())
                val paired = DirectKeys.paired(context)
                val name = paired[fingerprint] ?: pair(context, socket, input, fingerprint) ?: run {
                    Log.i(TAG, "direct: refused a computer that isn't paired (${fingerprint.take(8)})")
                    return socket.close()
                }
                socket.soTimeout = 0
                proven()
                session = Session(socket, fingerprint, name)
                start(context, session)
                val current = session
                while (true) {
                    val msg = read(input, current.label) { stream, bytes -> DirectFiles.data(current, stream, bytes) } ?: break
                    if (msg.optString("t") in DirectFiles.types) { DirectFiles.handle(context, current, msg); continue }
                    msg.put("from", session.id)
                    if (!Features.dispatch(context, msg)) dev.nearside.Trace.dropped(msg, "no feature takes it")
                }
            } catch (e: IOException) {
                Log.i(TAG, "direct: connection ended: ${e.javaClass.simpleName}")
            } finally {
                proven()
                runCatching { socket.close() }
                session?.close()
                session?.let { DirectFiles.closed(context, it) }
                if (session != null && sessions.remove(session)) {
                    refreshNotification(context)
                    if (sessions.isEmpty()) Features.computersChanged(context, false)
                }
            }
        }

        /**
         * A computer the phone doesn't know: only the one the pairing link named, and only if it
         * proves it knows the link's secret. Its name, once paired; null otherwise.
         */
        private fun pair(context: Context, socket: SSLSocket, input: DataInputStream, fingerprint: String): String? {
            val pending = PendingPairing.current ?: return null
            if (pending.expired || pending.computerFingerprint != fingerprint) {
                Log.i(TAG, "direct: pairing ${if (pending.expired) "expired" else "is for another computer"}")
                return null
            }
            val ask = read(input) ?: return null
            val phone = DirectKeys.fingerprint()
            val expected = DirectKeys.hmacHex(pending.secretHex, "nearside-pair-computer:$phone:$fingerprint")
            if (ask.optString("t") != "pair" || !java.security.MessageDigest.isEqual(ask.optString("proof").toByteArray(), expected.toByteArray())) {
                Log.i(TAG, "direct: a pairing attempt with the wrong proof")
                return null
            }
            PendingPairing.current = null // once
            val name = ask.optString("name").ifEmpty { pending.name }.take(100)
            val answer = JSONObject().put("t", "paired")
                .put("proof", DirectKeys.hmacHex(pending.secretHex, "nearside-pair-phone:$phone:$fingerprint"))
                .put("model", Build.MODEL)
            val out = DataOutputStream(socket.outputStream)
            val bytes = answer.toString().toByteArray()
            out.writeInt(bytes.size); out.writeByte(0); out.write(bytes); out.flush()
            DirectKeys.pair(context, fingerprint, name)
            Log.i(TAG, "direct: paired with $name")
            return name
        }

        private fun start(context: Context, session: Session) {
            val first = sessions.isEmpty()
            sessions += session
            refreshNotification(context)
            session.send(JSONObject().put("t", "hello").put("sdk", Build.VERSION.SDK_INT).put("shared", true).put("direct", true)
                .put("model", Build.MODEL).put("proto", Protocol.VERSION).put("features", JSONArray(Protocol.direct))
                // The computer sends a newer phone app if it has one (PhoneUpdate).
                .put("version", runCatching { context.packageManager.getPackageInfo(context.packageName, 0).longVersionCode }.getOrDefault(0L)))
            session.send(JSONObject().put("t", "app").put("linked", true))
            AppFeatures.registerAll()
            if (first) Features.computersChanged(context, true)
        }

        /** The next message; pieces of files on the way go to [data] (none before pairing). */
        private fun read(input: DataInputStream, label: String = "direct", data: ((Int, ByteArray) -> Unit)? = null): JSONObject? {
            while (true) {
                val length = input.readInt()
                if (length < 0 || length > MAX_FRAME) throw IOException("frame of $length bytes")
                val kind = input.readByte().toInt()
                val bytes = ByteArray(length)
                input.readFully(bytes)
                if (kind == 1 && length >= 4) {
                    val stream = java.nio.ByteBuffer.wrap(bytes, 0, 4).int
                    data?.invoke(stream, bytes.copyOfRange(4, length))
                    continue
                }
                if (kind != 0) continue
                return (runCatching { JSONObject(String(bytes)) }.getOrNull() ?: JSONObject())
                    .also { dev.nearside.Trace.received(label, it, length) }
            }
        }
    }
}
