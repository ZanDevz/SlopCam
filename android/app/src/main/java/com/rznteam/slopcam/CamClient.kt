package com.rznteam.slopcam

import java.io.DataInputStream
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetSocketAddress
import java.net.Socket
import java.nio.ByteBuffer
import java.security.GeneralSecurityException
import java.security.SecureRandom
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.locks.LockSupport
import kotlin.concurrent.thread

enum class Link { CONNECTING, CONNECTED, UNREACHABLE, REFUSED, OUTDATED }

/** Keeps the connection to the PC: video and controls over UDP, messages and clips over TCP. Reconnects until closed. */
class CamClient(
    private val pairing: Pairing,
    /** Who the PC knows this phone as, or null if it only has the code. */
    private var identity: Identity?,
    /** What to call this phone in the PC's list: JSON with name and system. */
    private val about: () -> ByteArray,
    private val listener: Listener,
    private val settings: () -> ByteArray,
    private val control: (dt: Double) -> ControlState,
) {
    /** Called on the network threads. */
    interface Listener {
        fun onLink(link: Link)
        /** The PC knows this phone from now on. Keep it: the code works only once. */
        fun onPaired(identity: Identity) = Unit
        fun onVideoFrame(frame: VideoFrame)
        fun onStatus(json: String)
        fun onPing(millis: Int)
        /** Where the thing is that the PC keeps in the middle, many times a second. */
        fun onTrack(box: Box) = Unit
        fun onClip(json: String) = Unit
        fun onChunk(id: Long, offset: Long, data: ByteBuffer) = Unit
    }

    @Volatile private var open = true
    private var confirmed = identity != null
    @Volatile private var socket: Socket? = null
    @Volatile private var receiver: VideoReceiver? = null
    private val sendLock = Any()
    private var sealer: RecordCipher? = null
    private val sender = Executors.newSingleThreadExecutor() // Android forbids network traffic on the main thread

    fun start() { thread(name = "cam-net", block = ::run) }

    fun close() {
        open = false
        sender.execute { runCatching { socket?.close() } }
        sender.shutdown()
    }

    private fun later(type: Int, payload: ByteArray = ByteArray(0)) {
        try { sender.execute { try { send(type, payload) } catch (_: IOException) { } } } catch (_: RejectedExecutionException) { }
    }

    fun sendSettings() = later(MSG_SETTINGS, settings())
    /** Asks the PC to measure how far this game turns for each step of the mouse. */
    fun calibrate() = later(MSG_CALIBRATE)
    fun photo(look: PhotoLook) = later(MSG_PHOTO, byteArrayOf(look.ordinal.toByte()))
    fun freecam(how: Int) = later(MSG_FREECAM, byteArrayOf(how.toByte()))
    /** Makes the PC look at the game's picture, so that it can start at once when something is picked. */
    fun trackReady() = later(MSG_TRACK, byteArrayOf(1))
    fun track(box: Box) = later(MSG_TRACK, byteArrayOf(2) + box.bytes())
    fun trackStop() = later(MSG_TRACK, byteArrayOf(0))
    fun fetch(id: Long, have: Long) = later(MSG_FETCH, ByteBuffer.allocate(12).putInt(id.toInt()).putLong(have).array())
    fun got(id: Long) = later(MSG_GOT, ByteBuffer.allocate(4).putInt(id.toInt()).array())
    fun needKey() { receiver?.requestKey() }

    private fun run() {
        while (open) {
            listener.onLink(Link.CONNECTING)
            var end = Link.UNREACHABLE
            for (host in pairing.hosts) {
                if (!open) return
                try {
                    val s = Socket()
                    socket = s
                    s.use {
                        it.tcpNoDelay = true
                        it.receiveBufferSize = 256 * 1024
                        it.connect(InetSocketAddress(host, pairing.port), 1500)
                        end = serve(it)
                    }
                    break
                } catch (_: IOException) {
                } catch (_: GeneralSecurityException) {
                }
            }
            if (!open) return
            listener.onLink(end)
            if (end == Link.REFUSED || end == Link.OUTDATED) return // retrying cannot help
            Thread.sleep(700)
        }
    }

    private fun serve(s: Socket): Link {
        s.soTimeout = 5000
        val input = DataInputStream(s.getInputStream().buffered(128 * 1024))
        val hello = ByteArray(HELLO.size + SessionKeys.NONCE_SIZE + SessionKeys.PUBLIC_KEY_SIZE)
        input.readFully(hello, 0, HELLO.size)
        if (!hello.copyOf(HELLO.size).contentEquals(HELLO)) return Link.OUTDATED
        input.readFully(hello, HELLO.size, hello.size - HELLO.size)
        val serverNonce = hello.copyOfRange(HELLO.size, HELLO.size + SessionKeys.NONCE_SIZE)
        val serverPublic = hello.copyOfRange(HELLO.size + SessionKeys.NONCE_SIZE, hello.size)
        val nonce = ByteArray(SessionKeys.NONCE_SIZE).also(SecureRandom()::nextBytes)
        val own = Ephemeral()
        val known = identity
        val id = known?.id ?: ByteArray(Identity.SIZE) // all zero: only the code
        val keys = SessionKeys(id, known?.key ?: pairing.key, serverNonce, nonce, serverPublic, own.public, own.agree(serverPublic))
        s.getOutputStream().write(id + nonce + own.public + keys.clientProof)
        val answer = ByteArray(33).also(input::readFully)
        if (answer[0] != 1.toByte() || !keys.isServerProof(answer.copyOfRange(1, 33))) {
            // Paired a moment ago, but the connection broke before the PC could write it down? Then the code still works.
            if (known != null && !confirmed) { identity = null; return Link.UNREACHABLE }
            return Link.REFUSED
        }
        if (known == null) identity = keys.identity.also(listener::onPaired)

        val opener = RecordCipher(keys.serverToClient)
        synchronized(sendLock) { sealer = RecordCipher(keys.clientToServer) }
        val video = VideoReceiver(listener::onVideoFrame).also { receiver = it }
        DatagramSocket().use { udp ->
            udp.connect(InetSocketAddress(s.inetAddress, pairing.port)) // takes packets from this PC only
            runCatching { udp.receiveBufferSize = 2 * 1024 * 1024 }
            runCatching { udp.trafficClass = 0xB8 } // expedited: routers send this ahead of other traffic
            listener.onLink(Link.CONNECTED)
            send(MSG_DEVICE, about())
            send(MSG_SETTINGS, settings())
            val threads = listOf(
                thread(name = "cam-video", priority = Thread.MAX_PRIORITY) { videoLoop(udp, keys, video) },
                thread(name = "cam-control", priority = Thread.MAX_PRIORITY) { controlLoop(s, udp, keys, video) },
            )
            try {
                while (open) {
                    val size = input.readInt()
                    if (size !in 17..RecordCipher.MAX_RECORD) throw IOException("Bad record size")
                    handle(opener.open(ByteArray(size).also(input::readFully)))
                    confirmed = true
                }
            } catch (_: IOException) { // the PC went away; the caller reconnects
            } finally {
                synchronized(sendLock) { sealer = null }
                receiver = null
                threads.forEach { it.interrupt() }
            }
        }
        return Link.UNREACHABLE
    }

    private fun handle(m: ByteArray) {
        val b = ByteBuffer.wrap(m)
        when (b.get().toInt()) {
            1 -> if (m.size > 14) {
                val key = b.get().toInt() == 1
                val pts = b.long
                listener.onVideoFrame(VideoFrame(key, pts, b.short.toInt() and 0xFFFF, b.short.toInt() and 0xFFFF, m.copyOfRange(14, m.size)))
            }
            2 -> listener.onStatus(String(m, 1, m.size - 1))
            4 -> listener.onClip(String(m, 1, m.size - 1))
            5 -> if (m.size > 13) { val id = b.int.toLong() and 0xFFFFFFFFL; listener.onChunk(id, b.long, b) }
        }
    }

    private fun videoLoop(udp: DatagramSocket, keys: SessionKeys, video: VideoReceiver) {
        val cipher = UdpCipher(keys.udpDown, keys.sessionId)
        val packet = DatagramPacket(ByteArray(2048), 2048)
        while (open && !udp.isClosed) {
            packet.length = 2048
            try { udp.receive(packet) } catch (_: IOException) { if (udp.isClosed) return else continue }
            val m = cipher.open(packet.data, packet.length) ?: continue
            if (m.kind == UdpCipher.TRACK) Box.parse(m.content)?.let(listener::onTrack)
            video.onPacket(m.kind, m.seq, m.content, System.nanoTime() / 1e6)
        }
    }

    private fun controlLoop(s: Socket, udp: DatagramSocket, keys: SessionKeys, video: VideoReceiver) {
        val cipher = UdpCipher(keys.udpUp, keys.sessionId)
        fun out(kind: Int, content: ByteArray) {
            val packet = cipher.seal(kind, content)
            try { udp.send(DatagramPacket(packet, packet.size)) } catch (_: IOException) { } // the next one says the same
        }
        try {
            val began = System.nanoTime()
            var last = began
            var nextSecond = began
            var overTcp = false
            while (open && !s.isClosed && !Thread.interrupted()) {
                val now = System.nanoTime()
                out(UdpCipher.CONTROL, control((now - last) / 1e9).bytes())
                last = now
                video.report(now / 1e6)?.let { out(UdpCipher.REPORT, it) }
                if (now >= nextSecond) {
                    nextSecond = now + 1_000_000_000
                    send(MSG_ALIVE, ByteArray(0))
                    if (video.ping >= 0) listener.onPing(video.ping.toInt().coerceAtLeast(1))
                    // Some networks swallow UDP. Slower, but it works.
                    if (!overTcp && !video.reachable && now - began > 2_500_000_000) { overTcp = true; send(MSG_USE_TCP, ByteArray(0)) }
                }
                LockSupport.parkNanos(CONTROL_PERIOD_NS - (System.nanoTime() - now))
            }
        } catch (_: IOException) { }
    }

    private fun send(type: Int, payload: ByteArray) = synchronized(sendLock) {
        val seal = sealer ?: return@synchronized
        socket?.getOutputStream()?.write(seal.seal(type, payload))
    }

    companion object {
        private val HELLO = "SLOP".toByteArray() + 5
        const val FREECAM_LEAVE = 0
        const val FREECAM_ENTER = 1
        /** The user switched it on: nudge the camera a little and see. */
        const val FREECAM_CHECK = 2
        const val FREECAM_TRUST = 3
        private const val MSG_SETTINGS = 1
        private const val MSG_ALIVE = 2
        private const val MSG_CALIBRATE = 3
        private const val MSG_PHOTO = 5
        private const val MSG_FETCH = 6
        private const val MSG_GOT = 7
        private const val MSG_FREECAM = 8
        private const val MSG_USE_TCP = 9
        private const val MSG_TRACK = 10
        private const val MSG_DEVICE = 11
        private const val CONTROL_PERIOD_NS = 1_000_000_000L / 120
    }
}
