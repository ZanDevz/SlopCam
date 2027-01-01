package com.rznteam.slopcam

import android.view.View
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.max
import kotlin.math.sin

/**
 * How the picture sits in the camera right now: leaned over and shaken. Every freecam smooths a shake away, and some have
 * no key for leaning, so that is done to the picture: here at once, and on the PC in photos.
 *
 * [angle] is how far the camera leans, clockwise, in degrees. [x] and [y] move the view right and down, in heights of the
 * shown picture, by at most [room]; the picture is enlarged by as much, so that no edge ever shows. [least] is
 * how much it is always enlarged, so that leaning does not make it grow and shrink.
 */
data class Pose(val angle: Float = 0f, val x: Float = 0f, val y: Float = 0f, val room: Float = 0f, val least: Float = 1f) {
    /** How much a picture of [w] x [h] has to be enlarged to stay filled, given that [allW] x [allH] were filmed. The PC uses the same formula. */
    fun enlarge(w: Double, h: Double, allW: Double, allH: Double): Double {
        val a = Math.toRadians(angle.toDouble()); val cos = abs(cos(a)); val sin = abs(sin(a)); val edge = 2 * room.coerceIn(0f, 0.2f) * h
        return max(max(1f, least).toDouble(), max((w * cos + h * sin) / (allW - edge), (h * cos + w * sin) / (allH - edge)))
    }

    /**
     * Where a point of the filmed picture shows on the screen, given the shapes (width by height) of what is shown and of all
     * that is filmed. [fx] and [fy] go from 0 to 1; the answer counts from the middle, in heights of the shown picture.
     */
    fun onScreen(fx: Float, fy: Float, shown: Float, filmed: Float): Pair<Float, Float> {
        val (w, h) = all(shown, filmed); val s = enlarge(shown.toDouble(), 1.0, w, h)
        val a = Math.toRadians(angle.toDouble()); val px = (fx - 0.5) * w - x; val py = (fy - 0.5) * h - y
        return (s * (px * cos(a) + py * sin(a))).toFloat() to (s * (py * cos(a) - px * sin(a))).toFloat()
    }

    /** The other way round: which point of the filmed picture lies under the finger. */
    fun inPicture(sx: Float, sy: Float, shown: Float, filmed: Float): Pair<Float, Float> {
        val (w, h) = all(shown, filmed); val s = enlarge(shown.toDouble(), 1.0, w, h)
        val a = Math.toRadians(angle.toDouble())
        return (((sx * cos(a) - sy * sin(a)) / s + x) / w + 0.5).toFloat() to (((sx * sin(a) + sy * cos(a)) / s + y) / h + 0.5).toFloat()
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

    companion object {
        /** Enlarged by this much, an upright picture stays filled at every angle. The PC zooms the freecam out by as much. */
        const val STEADY = 1.2f
        /** Width and height of all that is filmed, in heights of the shown picture. */
        fun all(shown: Float, filmed: Float) = if (filmed > shown) filmed.toDouble() to 1.0 else shown.toDouble() to (shown / filmed).toDouble()
    }
}
