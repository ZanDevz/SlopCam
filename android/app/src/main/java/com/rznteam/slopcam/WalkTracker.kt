package com.rznteam.slopcam

import android.content.Context
import android.opengl.EGL14
import android.opengl.EGLConfig
import android.opengl.GLES11Ext
import android.opengl.GLES20
import android.os.SystemClock
import android.view.Surface
import com.google.ar.core.Config
import com.google.ar.core.Session
import com.google.ar.core.TrackingState
import com.google.ar.core.exceptions.CameraNotAvailableException
import com.google.ar.core.exceptions.SessionPausedException
import com.google.ar.core.exceptions.UnavailableException
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.sqrt

/**
 * Adds up how far somebody walked with the phone, in metres: to its right, up, and ahead along the ground, each as the phone
 * was held at that moment. So it does not matter which way the room and the game's world lie to each other. Running totals,
 * so that a lost packet costs nothing. Plain Kotlin, for the tests.
 */
class Steps {
    /** How far the camera goes for a metre of the phone. */
    @Volatile var scale = 1.0
    var side = 0.0; private set
    var up = 0.0; private set
    var ahead = 0.0; private set
    private var last: FloatArray? = null
    private var lastNs = 0L

    /** Where the phone was is not known any more; what happens until the next [at] does not count. */
    fun lost() { last = null }

    /**
     * @param p where the phone is, in metres, y pointing up
     * @param view the way its back camera looks, [top] the way the upper edge of the upright screen points; both of length 1
     */
    fun at(p: FloatArray, view: FloatArray, top: FloatArray, timeNs: Long) {
        val before = last; val dt = (timeNs - lastNs) / 1e9
        last = p.copyOf(); lastNs = timeNs
        if (before == null || dt <= 0) return
        val dx = (p[0] - before[0]).toDouble(); val dy = (p[1] - before[1]).toDouble(); val dz = (p[2] - before[2]).toDouble()
        // Nobody moves like that: the tracker recognised the room and corrected itself.
        if (sqrt(dx * dx + dy * dy + dz * dz) > max(0.2, FASTEST * dt.coerceAtMost(0.3))) return
        // Looking straight down, ahead is where the top edge points; in between both agree.
        var hx = (view[0] - view[1] * top[0]).toDouble(); var hz = (view[2] - view[1] * top[2]).toDouble()
        val n = hypot(hx, hz)
        if (n < 1e-3) return
        hx /= n; hz /= n
        side += (-hz * dx + hx * dz) * scale; ahead += (hx * dx + hz * dz) * scale; up += dy * scale
    }

    private companion object { const val FASTEST = 5.0 }
}

/**
 * Finds out where the phone is in the room, with Google's ARCore: its back camera looks at the room and the phone's motion
 * sensors do the rest. The camera's pictures stay inside ARCore; they are neither shown nor stored nor sent.
 */
class WalkTracker(private val context: Context, private val onState: (State) -> Unit) {
    enum class State { STARTING, WALKING, LOST, FAILED }

    private val steps = Steps()
    var scale by steps::scale
    @Volatile private var running = true
    @Volatile var side = 0f; private set
    @Volatile var up = 0f; private set
    @Volatile var ahead = 0f; private set
    /** Whether it knows where the phone is at this moment. */
    @Volatile var sees = false; private set
    private val thread = Thread(::run, "cam-walk").apply { priority = Thread.MAX_PRIORITY }

    fun start() = thread.start()
    /** The camera is free again a moment later. */
    fun stop() { running = false; sees = false }

    private fun run() {
        var session: Session? = null
        val gl = Offscreen()
        try {
            onState(State.STARTING)
            val texture = gl.open()
            session = Session(context).apply {
                configure(Config(this).apply {
                    updateMode = Config.UpdateMode.BLOCKING
                    focusMode = Config.FocusMode.AUTO // close to a wheel or a wall it would otherwise only see a blur
                    planeFindingMode = Config.PlaneFindingMode.DISABLED
                    lightEstimationMode = Config.LightEstimationMode.DISABLED
                })
                setCameraTextureName(texture)
                setDisplayGeometry(Surface.ROTATION_0, 1080, 1920) // the app is always upright
            }
            if (resume(session)) follow(session) else if (running) onState(State.FAILED)
        } catch (_: UnavailableException) { if (running) onState(State.FAILED) }
        catch (_: CameraNotAvailableException) { if (running) onState(State.FAILED) }
        catch (_: SessionPausedException) { if (running) onState(State.FAILED) }
        catch (_: RuntimeException) { if (running) onState(State.FAILED) } // ARCore throws its own kinds, for example when the phone is out of memory
        finally {
            sees = false
            try { session?.pause() } catch (_: RuntimeException) { }
            session?.close()
            gl.close()
        }
    }

    /** The scanner for the code on the PC may still hold the camera for a moment. */
    private fun resume(session: Session): Boolean {
        repeat(12) {
            if (!running) return false
            try { session.resume(); return true } catch (_: CameraNotAvailableException) { Thread.sleep(300) }
        }
        return false
    }

    private fun follow(session: Session) {
        var lostAt = SystemClock.elapsedRealtime(); var told = State.STARTING
        val p = FloatArray(3)
        var lastNs = 0L; var newAt = lostAt
        while (running) {
            val frame = session.update()
            val now = SystemClock.elapsedRealtime()
            // The camera sent nothing new. For long that means another app took it, and then nobody knows where the phone is.
            val silent = frame.timestamp == lastNs
            if (silent) Thread.sleep(if (now - newAt < SILENT_MS) 2 else 20)
            if (silent && now - newAt < SILENT_MS) continue
            if (!silent) { lastNs = frame.timestamp; newAt = now }
            if (!silent && frame.camera.trackingState == TrackingState.TRACKING) {
                val pose = frame.camera.displayOrientedPose
                pose.getTranslation(p, 0)
                val back = pose.zAxis
                steps.at(p, floatArrayOf(-back[0], -back[1], -back[2]), pose.yAxis, lastNs)
                side = steps.side.toFloat(); up = steps.up.toFloat(); ahead = steps.ahead.toFloat()
                sees = true; lostAt = now
                if (told != State.WALKING) { told = State.WALKING; onState(told) }
            } else {
                steps.lost(); sees = false
                // It takes a moment at first, and loses its way for a blink now and then. Only say so when it lasts.
                if (told != State.LOST && now - lostAt > if (told == State.STARTING) 9000 else 1200) { told = State.LOST; onState(told) }
            }
        }
    }

    private companion object { const val SILENT_MS = 500 }

    /** ARCore hands its pictures to a texture, so it wants a graphics context, although nothing is ever drawn. */
    private class Offscreen {
        private val display = EGL14.eglGetDisplay(EGL14.EGL_DEFAULT_DISPLAY)
        private var surface = EGL14.EGL_NO_SURFACE
        private var context = EGL14.EGL_NO_CONTEXT

        fun open(): Int {
            val version = IntArray(2)
            check(EGL14.eglInitialize(display, version, 0, version, 1))
            val configs = arrayOfNulls<EGLConfig>(1); val count = IntArray(1)
            check(EGL14.eglChooseConfig(display, intArrayOf(EGL14.EGL_RENDERABLE_TYPE, EGL14.EGL_OPENGL_ES2_BIT, EGL14.EGL_SURFACE_TYPE, EGL14.EGL_PBUFFER_BIT, EGL14.EGL_NONE), 0, configs, 0, 1, count, 0) && count[0] > 0)
            context = EGL14.eglCreateContext(display, configs[0], EGL14.EGL_NO_CONTEXT, intArrayOf(EGL14.EGL_CONTEXT_CLIENT_VERSION, 2, EGL14.EGL_NONE), 0)
            surface = EGL14.eglCreatePbufferSurface(display, configs[0], intArrayOf(EGL14.EGL_WIDTH, 1, EGL14.EGL_HEIGHT, 1, EGL14.EGL_NONE), 0)
            check(EGL14.eglMakeCurrent(display, surface, surface, context))
            val texture = IntArray(1)
            GLES20.glGenTextures(1, texture, 0)
            GLES20.glBindTexture(GLES11Ext.GL_TEXTURE_EXTERNAL_OES, texture[0])
            return texture[0]
        }

        fun close() { // the display itself belongs to the whole app, which draws with it
            EGL14.eglMakeCurrent(display, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_SURFACE, EGL14.EGL_NO_CONTEXT)
            if (surface != EGL14.EGL_NO_SURFACE) EGL14.eglDestroySurface(display, surface)
            if (context != EGL14.EGL_NO_CONTEXT) EGL14.eglDestroyContext(display, context)
        }
    }
}
