package com.rznteam.slopcam

import android.util.Log

/**
 * Counts what happens to the pictures, for finding out where they get stuck. Silent unless somebody with the phone on a
 * cable asks for it: adb shell setprop log.tag.SlopCam DEBUG, then restart the app. Only counts, nothing personal.
 */
object Trace {
    val on = runCatching { Log.isLoggable("SlopCam", Log.DEBUG) }.getOrDefault(false)
    private val sums = java.util.TreeMap<String, DoubleArray>() // count, sum, largest
    private var since = 0L

    private val path = StringBuilder()
    private var points = 0

    /** What the sensors said and where the camera was sent, for comparing it with what the game then shows. */
    fun motion(vararg values: Float) {
        if (!on) return
        path.append(System.currentTimeMillis()).append(',').append(values.joinToString(",") { "%.3f".format(java.util.Locale.ROOT, it) }).append(';')
        if (++points < 12) return
        Log.d("SlopCam", "motion $path")
        path.clear(); points = 0
    }

    fun add(what: String, value: Double = 0.0) {
        if (!on) return
        val line = synchronized(sums) {
            sums.getOrPut(what) { DoubleArray(3) }.let { it[0]++; it[1] += value; it[2] = maxOf(it[2], value) }
            val now = System.nanoTime()
            if (now - since < 1_000_000_000) return
            since = now
            sums.entries.joinToString(" | ") { (k, v) -> "%s %d".format(k, v[0].toInt()) + if (v[2] > 0) " avg %.1f max %.1f".format(v[1] / v[0], v[2]) else "" }.also { sums.clear() }
        }
        Log.d("SlopCam", line)
    }
}
