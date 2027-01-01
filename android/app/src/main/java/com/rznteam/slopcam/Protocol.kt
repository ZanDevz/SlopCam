package com.rznteam.slopcam

import java.math.BigInteger
import java.nio.ByteBuffer
import java.security.GeneralSecurityException
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.interfaces.ECPublicKey
import java.security.spec.ECGenParameterSpec
import java.security.spec.ECPoint
import java.security.spec.ECPublicKeySpec
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlin.math.abs

/** How the PC knows this phone again: made by both sides when they were paired. The PC can forget it, and then only a new code helps. */
class Identity(val id: ByteArray, val key: ByteArray) {
    override fun toString() = (id + key).joinToString("") { "%02x".format(it) }

    companion object {
        const val SIZE = 16
        fun parse(hex: String?): Identity? {
            if (hex == null || hex.length != 4 * SIZE || hex.any { it.digitToIntOrNull(16) == null }) return null
            val b = ByteArray(2 * SIZE) { hex.substring(2 * it, 2 * it + 2).toInt(16).toByte() }
            return Identity(b.copyOf(SIZE), b.copyOfRange(SIZE, 2 * SIZE))
        }
    }
}

/**
 * Key schedule and mutual proof for a session. See docs/PROTOCOL.md. The secret from the QR code proves who is talking the
 * first time, and the phone's own key after that; the one-time P-256 keys make every session's traffic unreadable even to somebody who learns that secret later.
 */
class SessionKeys(id: ByteArray, key: ByteArray, serverNonce: ByteArray, clientNonce: ByteArray, serverPublic: ByteArray, clientPublic: ByteArray, shared: ByteArray) {
    val clientProof: ByteArray
    val serverProof: ByteArray
    val serverToClient: ByteArray
    val clientToServer: ByteArray
    val udpUp: ByteArray
    val udpDown: ByteArray
    val sessionId: Int
    /** Who this phone is from now on, if it was paired just now. */
    val identity: Identity

    init {
        val said = arrayOf(id, serverNonce, clientNonce, serverPublic, clientPublic, shared)
        clientProof = mac(key, "client", *said)
        serverProof = mac(key, "server", *said)
        val session = mac(key, "session", *said)
        serverToClient = mac(session, "s2c").copyOf(16)
        clientToServer = mac(session, "c2s").copyOf(16)
        udpUp = mac(session, "udp-up").copyOf(16)
        udpDown = mac(session, "udp-down").copyOf(16)
        sessionId = ByteBuffer.wrap(mac(session, "id")).int
        identity = Identity(mac(session, "device-id").copyOf(16), mac(session, "device").copyOf(16))
    }

    fun isServerProof(proof: ByteArray) = MessageDigest.isEqual(proof, serverProof)

    private fun mac(key: ByteArray, label: String, vararg parts: ByteArray): ByteArray =
        Mac.getInstance("HmacSHA256").run {
            init(SecretKeySpec(key, "HmacSHA256"))
            update(label.toByteArray(Charsets.US_ASCII))
            parts.forEach(::update)
            doFinal()
        }

    companion object {
        const val NONCE_SIZE = 16
        const val PUBLIC_KEY_SIZE = 65
    }
}

/** This side's one-time key for a single connection. */
class Ephemeral {
    private val own = KeyPairGenerator.getInstance("EC").apply { initialize(ECGenParameterSpec("secp256r1")) }.generateKeyPair()
    private val curve = (own.public as ECPublicKey).params

    /** Uncompressed point: 04, X, Y. */
    val public: ByteArray = (own.public as ECPublicKey).w.let { byteArrayOf(4) + fixed(it.affineX) + fixed(it.affineY) }

    /** The X coordinate both sides arrive at. */
    fun agree(other: ByteArray): ByteArray {
        if (other.size != SessionKeys.PUBLIC_KEY_SIZE || other[0] != 4.toByte()) throw GeneralSecurityException("Bad public key")
        val x = BigInteger(1, other.copyOfRange(1, 33)); val y = BigInteger(1, other.copyOfRange(33, 65))
        val p = (curve.curve.field as java.security.spec.ECFieldFp).p
        if (x >= p || y >= p || (y * y - (x * x * x + curve.curve.a * x + curve.curve.b)).mod(p).signum() != 0) throw GeneralSecurityException("Not on the curve")
        val theirs = KeyFactory.getInstance("EC").generatePublic(ECPublicKeySpec(ECPoint(x, y), curve))
        return KeyAgreement.getInstance("ECDH").run { init(own.private); doPhase(theirs, true); generateSecret() }
    }

    private fun fixed(n: BigInteger): ByteArray = n.toByteArray().let { b -> if (b.size >= 32) b.copyOfRange(b.size - 32, b.size) else ByteArray(32 - b.size) + b }
}

/** One direction of the TCP channel: AES-GCM records with an implicit counter nonce. */
class RecordCipher(key: ByteArray) {
    private val key = SecretKeySpec(key, "AES")
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private var counter = 0L

    fun seal(type: Int, payload: ByteArray): ByteArray {
        cipher.init(Cipher.ENCRYPT_MODE, key, nonce())
        val body = cipher.doFinal(byteArrayOf(type.toByte()) + payload)
        return ByteBuffer.allocate(4 + body.size).putInt(body.size).put(body).array()
    }

    fun open(body: ByteArray): ByteArray {
        cipher.init(Cipher.DECRYPT_MODE, key, nonce())
        return cipher.doFinal(body)
    }

    private fun nonce() = GCMParameterSpec(TAG_BITS, ByteBuffer.allocate(12).putInt(0).putLong(counter++).array())

    companion object {
        const val TAG_BITS = 128
        const val MAX_RECORD = 8 * 1024 * 1024
    }
}

/**
 * One direction of the UDP channel: 'S' 'C' kind session sequence, then the sealed content. The sequence number doubles
 * as the nonce and each direction has its own key, so a nonce never repeats.
 */
class UdpCipher(key: ByteArray, private val session: Int) {
    private val key = SecretKeySpec(key, "AES")
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private var next = 0

    class Opened(val kind: Int, val seq: Long, val content: ByteArray)

    fun seal(kind: Int, content: ByteArray): ByteArray {
        val packet = ByteBuffer.allocate(HEADER + content.size + 16)
        packet.put('S'.code.toByte()).put('C'.code.toByte()).put(kind.toByte()).putInt(session).putInt(next)
        cipher.init(Cipher.ENCRYPT_MODE, key, nonce(next++))
        cipher.updateAAD(packet.array(), 0, HEADER)
        cipher.doFinal(content, 0, content.size, packet.array(), HEADER)
        return packet.array()
    }

    /** Null for anything the PC did not send in this session. */
    fun open(packet: ByteArray, size: Int): Opened? {
        if (size < HEADER + 16 || packet[0] != 'S'.code.toByte() || packet[1] != 'C'.code.toByte()) return null
        val head = ByteBuffer.wrap(packet)
        if (head.getInt(3) != session) return null
        val seq = head.getInt(7)
        return try {
            cipher.init(Cipher.DECRYPT_MODE, key, nonce(seq))
            cipher.updateAAD(packet, 0, HEADER)
            Opened(packet[2].toInt(), seq.toLong() and 0xFFFFFFFFL, cipher.doFinal(packet, HEADER, size - HEADER))
        } catch (_: GeneralSecurityException) { null }
    }

    private fun nonce(seq: Int) = GCMParameterSpec(RecordCipher.TAG_BITS, ByteBuffer.allocate(12).putInt(1).putLong(seq.toLong() and 0xFFFFFFFFL).array())

    companion object {
        const val HEADER = 11
        const val CONTROL = 1
        const val REPORT = 2
        const val VIDEO = 3
        const val ECHO = 4
        const val TRACK = 5
    }
}

/**
 * Everything the phone's controls say right now. Angles and zoom are running totals, so lost packets cost nothing.
 * [pose] tells how far the camera leans, which the PC does with the game's own keys if it has them, and how the picture shakes.
 * [speed] is how fast the camera flies, as a share of the game's own speed. The last three are metres that somebody walked
 * with the phone, in all: nobody does at the moment, so they stay 0.
 */
data class ControlState(
    val epoch: Int = 0, val flags: Int = 0,
    val yaw: Float = 0f, val pitch: Float = 0f,
    val moveX: Float = 0f, val moveY: Float = 0f, val moveZ: Float = 0f,
    val zoom: Float = 0f, val pose: Pose = Pose(), val speed: Float = 1f,
    val walkRight: Float = 0f, val walkUp: Float = 0f, val walkAhead: Float = 0f,
) {
    fun bytes(): ByteArray = ByteBuffer.allocate(SIZE)
        .put(epoch.toByte()).putShort(flags.toShort())
        .putFloat(yaw).putFloat(pitch).putFloat(pose.angle).putFloat(moveX).putFloat(moveY).putFloat(moveZ).putFloat(zoom)
        .putFloat(pose.x).putFloat(pose.y).putFloat(pose.room).putFloat(speed)
        .putFloat(walkRight).putFloat(walkUp).putFloat(walkAhead).array()

    companion object {
        const val SIZE = 59
        const val AIM = 1
        const val WALK = 2
        const val HOLD_RIGHT = 16
    }
}

/** Something in the filmed picture: its middle and size, from 0 to 1. A size of 0 lets the PC find out how large it is. */
data class Box(val x: Float, val y: Float, val w: Float = 0f, val h: Float = 0f, val searching: Boolean = false) {
    fun bytes(): ByteArray = ByteBuffer.allocate(16).putFloat(x).putFloat(y).putFloat(w).putFloat(h).array()

    companion object {
        /** From a packet of the PC. Null for nonsense. */
        fun parse(c: ByteArray): Box? {
            if (c.size != 17) return null
            val b = ByteBuffer.wrap(c); val state = b.get().toInt()
            val v = FloatArray(4) { b.getFloat() }
            return if (state !in 1..2 || v.any { !it.isFinite() || abs(it) > 4 }) null else Box(v[0], v[1], v[2], v[3], state == 2)
        }
    }
}

/** What the QR code says: where the PC is and the secret shared with it. */
data class Pairing(val hosts: List<String>, val port: Int, val key: ByteArray, val name: String, val link: String) {
    companion object {
        /** Only addresses of the own network: a code must never send the phone out to the internet. */
        private fun isLocal(host: String): Boolean {
            val b = host.split('.').map { it.toIntOrNull()?.takeIf { n -> n in 0..255 && it.length <= 3 } ?: return false }
            if (b.size != 4) return false
            return b[0] == 10 || b[0] == 127 || (b[0] == 172 && b[1] in 16..31) || (b[0] == 192 && b[1] == 168) ||
                (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] in 64..127)
        }

        fun parse(link: String): Pairing? {
            if (!link.startsWith("slopcam://pair?") || link.length > 500) return null
            val query = link.substringAfter('?').split('&').associate { it.substringBefore('=') to it.substringAfter('=', "") }
            if (query["v"] != "1") return null
            val hosts = query["h"].orEmpty().split(',').filter(::isLocal).take(6)
            val port = query["p"]?.toIntOrNull()?.takeIf { it in 1..65535 } ?: return null
            val key = try { java.util.Base64.getUrlDecoder().decode(query["k"].orEmpty()) } catch (_: IllegalArgumentException) { return null }
            if (hosts.isEmpty() || key.size != 16) return null
            val name = try { java.net.URLDecoder.decode(query["n"].orEmpty(), "UTF-8") } catch (_: IllegalArgumentException) { "" }
            return Pairing(hosts, port, key, name.filter { !it.isISOControl() }.take(40).ifBlank { "PC" }, link)
        }
    }
}
