package com.rznteam.slopcam

import java.nio.ByteBuffer
import java.util.TreeMap
import kotlin.math.max
import kotlin.math.min

class VideoFrame(val isKey: Boolean, val ptsUs: Long, val width: Int, val height: Int, val data: ByteArray)

/**
 * Puts the small UDP packets back together into pictures, asks for the ones that got lost, and measures how well the
 * Wi-Fi copes. Plain Kotlin, so all of it runs in unit tests. Thread safe.
 */
class VideoReceiver(private val deliver: (VideoFrame) -> Unit) {
    private class Lost(val since: Double) { var asked = 0.0; var times = 0 }
    private class Picture(val key: Boolean, val ptsUs: Long, val width: Int, val height: Int, count: Int) {
        val parts = arrayOfNulls<ByteArray>(count)
        var left = count
    }

    private val lost = TreeMap<Long, Lost>()
    private val arriving = TreeMap<Long, Picture>()
    private val whole = TreeMap<Long, Picture>()
    private var highest = -1L
    private var nextFrame = 0L
    private var needKey = true
    private var sawVideo = false
    private var blockedSince = -1.0

    private var received = 0
    private var missed = 0
    private var fastest = Double.MAX_VALUE
    private var clockBase: Int? = null
    private var queue = 0.0
    private var reported = 0.0

    /** Milliseconds to the PC and back. */
    @Volatile var ping = -1.0; private set
    /** Anything at all came in over UDP. */
    @Volatile var reachable = false; private set

    /** The decoder lost its place, for example because the app was in the background. */
    @Synchronized fun requestKey() { needKey = true }

    fun onPacket(kind: Int, seq: Long, content: ByteArray, nowMs: Double) {
        val ready = synchronized(this) { take(kind, seq, content, nowMs) }
        ready.forEach(deliver)
    }

    private fun take(kind: Int, seq: Long, c: ByteArray, now: Double): List<VideoFrame> {
        reachable = true
        received++
        val repaired = lost.remove(seq) != null
        if (seq > highest) {
            if (highest >= 0 && seq - highest < 2000) for (i in highest + 1 until seq) lost[i] = Lost(now)
            highest = seq
        }
        val b = ByteBuffer.wrap(c)
        if (kind == UdpCipher.ECHO && c.size == 4) {
            val trip = (now.toLong().toInt() - b.int).toDouble()
            if (trip in 0.0..5000.0) ping = if (ping < 0) trip else ping + (trip - ping) * 0.15
            return emptyList()
        }
        if (kind != UdpCipher.VIDEO || c.size <= HEADER) return emptyList()
        sawVideo = true
        Trace.add("video packet, late by", (now.toLong().toInt() - b.getInt(17) - (clockBase ?: (now.toLong().toInt() - b.getInt(17)))).toDouble())
        val id = b.int.toLong() and 0xFFFFFFFFL
        val index = b.short.toInt() and 0xFFFF
        val count = b.short.toInt() and 0xFFFF
        val key = b.get().toInt() == 1
        val pts = b.long
        val sent = b.int
        val width = b.short.toInt() and 0xFFFF
        val height = b.short.toInt() and 0xFFFF
        if (index >= count || width == 0 || height == 0) return emptyList()

        if (!repaired) { // how much later than the luckiest packet this one is: the length of the queue on the way
            val base = clockBase ?: (now.toLong().toInt() - sent).also { clockBase = it }
            val under = (now.toLong().toInt() - sent - base).toDouble()
            fastest = min(fastest + 0.0005, under)
            queue += (under - fastest - queue) * 0.1
        }
        if (id < nextFrame) return emptyList()
        val p = arriving.getOrPut(id) { if (whole.containsKey(id)) return emptyList(); Picture(key, pts, width, height, count) }
        if (index >= p.parts.size || p.parts[index] != null) return emptyList()
        p.parts[index] = c.copyOfRange(HEADER, c.size)
        if (--p.left > 0) return emptyList()
        arriving.remove(id)
        whole[id] = p
        return inOrder(now)
    }

    /** Pictures build on each other, so they come out in order; a hole is only skipped at a key frame. */
    private fun inOrder(now: Double): List<VideoFrame> {
        val out = ArrayList<VideoFrame>(1)
        while (whole.isNotEmpty()) {
            var id = whole.firstKey()
            if (id != nextFrame || needKey) {
                val fresh = whole.entries.firstOrNull { it.value.key }?.key
                if (fresh == null) {
                    if (blockedSince < 0) blockedSince = now
                    if (now - blockedSince > PATIENCE_MS) { needKey = true; whole.clear() } // no chance any more
                    return out
                }
                id = fresh
                whole.headMap(fresh).clear()
            }
            val p = whole.remove(id)!!
            nextFrame = id + 1
            if (p.key) Trace.add("key frame, KB", p.parts.sumOf { it!!.size } / 1000.0)
            if (blockedSince >= 0) Trace.add("unblocked after", now - blockedSince)
            needKey = false
            blockedSince = -1.0
            arriving.headMap(nextFrame).clear()
            val data = ByteArray(p.parts.sumOf { it!!.size })
            var at = 0
            for (part in p.parts) { part!!.copyInto(data, at); at += part.size }
            out += VideoFrame(p.key, p.ptsUs, p.width, p.height, data)
        }
        blockedSince = if (arriving.isEmpty()) -1.0 else blockedSince
        return out
    }

    /** What to tell the PC now, or null if it can wait. Ask often: lost packets are wanted back quickly. */
    @Synchronized
    fun report(nowMs: Double): ByteArray? {
        val ask = ArrayList<Long>()
        val each = lost.entries.iterator()
        while (each.hasNext()) {
            val (seq, l) = each.next()
            val age = nowMs - l.since
            if (age > PATIENCE_MS) { each.remove(); Trace.add("gave up", l.times.toDouble()); continue }
            // Packets may overtake each other by a little; and an answer needs its time.
            val wait = max(25.0, ping * 1.3) * (1 shl max(0, l.times - 1))
            if (age < 6 || (l.times > 0 && nowMs - l.asked < wait) || ask.size == MAX_ASK) continue
            if (l.times++ == 0) missed++
            l.asked = nowMs
            ask += seq
        }
        if (ask.isEmpty() && nowMs - reported < 45) return null
        reported = nowMs
        if (whole.isNotEmpty() && blockedSince >= 0 && nowMs - blockedSince > PATIENCE_MS) { needKey = true; whole.clear(); blockedSince = -1.0 }
        val b = ByteBuffer.allocate(12 + 4 * ask.size)
            .putInt(nowMs.toLong().toInt()).putShort(min(received, 65535).toShort()).putShort(min(missed, 65535).toShort())
            .putShort(queue.coerceIn(0.0, 60000.0).toInt().toShort()).put(if (needKey && sawVideo) 1 else 0).put(ask.size.toByte())
        ask.forEach { b.putInt(it.toInt()) }
        if (needKey && sawVideo) Trace.add("wants key")
        Trace.add("7queue", queue); Trace.add("8lost", missed.toDouble()); Trace.add("9ping", max(0.0, ping))
        received = 0; missed = 0
        return b.array()
    }

    companion object {
        const val HEADER = 25
        private const val MAX_ASK = 64
        /** A fresh start costs the PC most of a second, so a late packet is worth waiting for nearly as long. */
        private const val PATIENCE_MS = 700.0
    }
}

/**
 * Tells a pile of pictures that a Wi-Fi hiccup let loose all at once, which a decoder clears in a moment, from a phone that
 * is too slow and falls further and further behind.
 */
class Backlog {
    private var since = -1.0

    /** @return true if skipping ahead is the only way out. */
    fun hopeless(waiting: Int, nowMs: Double): Boolean {
        if (waiting <= 10) { since = -1.0; return false }
        if (since < 0) since = nowMs
        return (waiting > 60 || nowMs - since > 400).also { if (it) since = -1.0 }
    }
}

/**
 * Decides when a decoded picture goes on the screen. Pictures arrive unevenly; shown at once, they stutter. This holds
 * the early ones back by just as much as the late ones recently needed, and by nothing when the Wi-Fi is calm.
 */
class PlayoutClock {
    private var best = Long.MAX_VALUE
    private var spread = 0.0

    /** @return the time in nanoseconds at which to show the picture that is ready now. */
    fun due(ptsUs: Long, nowNs: Long): Long {
        val offset = nowNs - ptsUs * 1000
        if (best == Long.MAX_VALUE || offset < best - JUMP_NS || offset > best + JUMP_NS) { best = offset; spread = 0.0 } // a new stream
        best = min(best + 4000, offset) // lets the clocks of phone and PC drift apart
        spread = max(spread * 0.993, (offset - best).toDouble())
        return max(nowNs, ptsUs * 1000 + best + min(spread, MOST_NS).toLong())
    }

    private companion object {
        const val JUMP_NS = 700_000_000L
        const val MOST_NS = 20e6
    }
}
