package com.rznteam.slopcam

import android.view.View
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.max
import kotlin.math.sin

/**
 * How the picture sits in the camera right now: leaned over and shaken. Most games' freecam has no key for leaning, and all of
 * them smooth a shake away, so both are done to the picture: here at once, and on the PC in recordings and photos.
 *
 * [angle] is how far the camera leans, clockwise, in degrees. [x] and [y] move the view right and down, in heights of the
 * shown picture, by at most [room]; the picture is enlarged by as much, so that no edge ever shows.
 */
data class Pose(val angle: Float = 0f, val x: Float = 0f, val y: Float = 0f, val room: Float = 0f) {
    /** How much a picture of [w] x [h] has to be enlarged to stay filled, given that [allW] x [allH] were filmed. The PC uses the same formula. */
    fun enlarge(w: Double, h: Double, allW: Double, allH: Double): Double {
        val a = Math.toRadians(angle.toDouble()); val cos = abs(cos(a)); val sin = abs(sin(a)); val edge = 2 * room.coerceIn(0f, 0.2f) * h
        return max(1.0, max((w * cos + h * sin) / (allW - edge), (h * cos + w * sin) / (allH - edge)))
    }

    /** Lays [view], which shows everything that was filmed, so that its middle of shape [shown] (width by height) is held like the camera. */
    fun applyTo(view: View, shown: Float) {
        val allW = view.width.toDouble(); val allH = view.height.toDouble()
        if (allW <= 0 || allH <= 0 || shown <= 0) return
        val h = if (allW / allH > shown) allH else allW / shown
        val s = enlarge(h * shown, h, allW, allH)
        val a = Math.toRadians(angle.toDouble()); val dx = x * h * s; val dy = y * h * s
        // A camera that leans clockwise sees the world lean the other way.
        view.rotation = -angle
        view.scaleX = s.toFloat(); view.scaleY = s.toFloat()
        view.translationX = -(dx * cos(a) + dy * sin(a)).toFloat()
        view.translationY = -(dy * cos(a) - dx * sin(a)).toFloat()
    }
}
