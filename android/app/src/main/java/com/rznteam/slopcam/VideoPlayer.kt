package com.rznteam.slopcam

import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaFormat
import android.os.Build
import android.view.Surface
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread

/** Decodes the stream straight to the screen, evenly paced and always close to the newest picture. */
class VideoPlayer(private val onKeyNeeded: () -> Unit) {
    private val lock = Any()
    private var surface: Surface? = null
    private var codec: MediaCodec? = null
    private var adaptive = false
    private var size = 0 to 0
    private var most = 0 to 0
    private var needKey = true
    private val shown = AtomicInteger()
    private var cameAt = System.nanoTime()
    private var madeAt = 0L
    private val fedAt = java.util.concurrent.ConcurrentHashMap<Long, Long>()
    private val backlog = Backlog()
    private val waiting = LinkedBlockingQueue<VideoFrame>()
    @Volatile private var open = true

    /** The shorter side of the sharpest picture that was ordered; the decoder makes room for it. */
    @Volatile var sharpest = 1080
    /** The phone's decoder refused to work. */
    @Volatile var failed = false; private set

    init {
        thread(name = "cam-decode", priority = Thread.MAX_PRIORITY) {
            while (open) waiting.poll(200, TimeUnit.MILLISECONDS)?.let(::decode)
        }
    }

    /** Pictures shown since the last call. */
    fun takeShownCount() = shown.getAndSet(0)

    fun setSurface(s: Surface?) = synchronized(lock) {
        if (s === surface) return@synchronized
        stop()
        surface = s
        if (s != null) onKeyNeeded()
    }

    /** Never blocks the network. */
    fun play(frame: VideoFrame) {
        val now = System.nanoTime()
        Trace.add("1in gap", (now - cameAt) / 1e6)
        cameAt = now
        Trace.add("0made gap", (frame.ptsUs - madeAt) / 1e3)
        madeAt = frame.ptsUs
        Trace.add("2waiting", waiting.size.toDouble())
        if (backlog.hopeless(waiting.size, now / 1e6)) { // the phone cannot keep up: skip ahead instead of falling behind
            waiting.clear()
            synchronized(lock) { needKey = true }
            onKeyNeeded()
        }
        waiting.add(frame)
    }

    private fun decode(frame: VideoFrame) = synchronized(lock) {
        if (needKey && !frame.isKey) return@synchronized
        try {
            if (frame.width to frame.height != size) {
                if (!adaptive || frame.width > most.first || frame.height > most.second) stop()
                size = frame.width to frame.height
            }
            val c = codec ?: start() ?: return@synchronized
            val index = c.dequeueInputBuffer(200_000)
            val room = if (index < 0) null else c.getInputBuffer(index)
            if (room == null || room.capacity() < frame.data.size) { stop(); onKeyNeeded(); return@synchronized }
            room.put(frame.data)
            if (Trace.on) { if (fedAt.size > 100) fedAt.clear(); fedAt[frame.ptsUs] = System.nanoTime() }
            c.queueInputBuffer(index, 0, frame.data.size, frame.ptsUs, if (frame.isKey) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0)
            needKey = false
            failed = false
        } catch (_: IllegalStateException) { stop(); onKeyNeeded() // the decoder failed or lost its surface: start again at the next key frame
        } catch (_: java.io.IOException) { failed = true
        } catch (_: IllegalArgumentException) { failed = true; stop() }
    }

    private fun start(): MediaCodec? {
        val target = surface?.takeIf { it.isValid } ?: return null
        val (w, h) = size
        val decoder = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
        try {
            val can = decoder.codecInfo.getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_AVC)
            val grow = maxOf(1.0, sharpest.toDouble() / minOf(w, h))
            most = (w * grow).toInt() + 16 to (h * grow).toInt() + 16
            adaptive = can.isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_AdaptivePlayback) &&
                can.videoCapabilities?.isSizeSupported(most.first and 15.inv(), most.second and 15.inv()) == true
            val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, w, h).apply {
                setInteger(MediaFormat.KEY_PRIORITY, 0)
                setInteger(MediaFormat.KEY_OPERATING_RATE, 120) // clock the decoder up: it finishes each picture sooner
                setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, 2 * 1024 * 1024)
                if (adaptive) { setInteger(MediaFormat.KEY_MAX_WIDTH, most.first and 15.inv()); setInteger(MediaFormat.KEY_MAX_HEIGHT, most.second and 15.inv()) }
                if (Build.VERSION.SDK_INT >= 30 && can.isFeatureSupported(MediaCodecInfo.CodecCapabilities.FEATURE_LowLatency)) setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            }
            try { decoder.configure(format, target, null, 0) } catch (_: IllegalStateException) {
                // Some cheap decoders dislike the extras. Try once more with the bare minimum.
                adaptive = false
                decoder.reset()
                decoder.configure(MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, w, h), target, null, 0)
            }
            if (Trace.on) decoder.setOnFrameRenderedListener({ _, _, _ -> Trace.add("6on screen") }, android.os.Handler(android.os.Looper.getMainLooper()))
            decoder.start()
        } catch (e: RuntimeException) { decoder.release(); throw e }
        codec = decoder
        thread(name = "cam-screen", priority = Thread.MAX_PRIORITY) { drain(decoder) }
        return decoder
    }

    private fun drain(c: MediaCodec) {
        val info = MediaCodec.BufferInfo()
        val clock = PlayoutClock()
        try {
            while (true) {
                var newest = c.dequeueOutputBuffer(info, 100_000)
                if (newest < 0) continue
                var now = System.nanoTime()
                fedAt.remove(info.presentationTimeUs)?.let { Trace.add("3decode", (now - it) / 1e6) }
                var due = clock.due(info.presentationTimeUs, now)
                // Several at once: a hiccup just ended. Only the last of the overdue ones is worth showing.
                while (due <= now) {
                    val next = c.dequeueOutputBuffer(info, 0)
                    if (next == MediaCodec.INFO_TRY_AGAIN_LATER) break
                    if (next < 0) continue
                    c.releaseOutputBuffer(newest, false)
                    Trace.add("4skipped")
                    newest = next
                    now = System.nanoTime()
                    due = clock.due(info.presentationTimeUs, now)
                }
                c.releaseOutputBuffer(newest, due)
                Trace.add("5released, held", (due - now) / 1e6)
                shown.incrementAndGet()
            }
        } catch (_: IllegalStateException) { } // stopped
    }

    private fun stop() {
        codec?.let { runCatching { it.stop() }; it.release() }
        codec = null
        needKey = true
    }

    /** A new connection starts from nothing. */
    fun reset() { waiting.clear(); synchronized(lock) { stop(); size = 0 to 0 } }

    fun release() { open = false; reset(); synchronized(lock) { surface = null } }
}
