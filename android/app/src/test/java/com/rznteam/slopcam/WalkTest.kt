package com.rznteam.slopcam

import org.junit.Assert.assertEquals
import org.junit.Test
import kotlin.math.PI
import kotlin.math.cos
import kotlin.math.sin

class WalkTest {
    private val steps = Steps()
    private var ns = 0L

    /** The phone is at x, y, z (z points south), looks [yaw] degrees to the right of north and [pitch] up, and leans [roll] clockwise. */
    private fun at(x: Double, y: Double, z: Double, yaw: Double = 0.0, pitch: Double = 0.0, roll: Double = 0.0) {
        val a = yaw * PI / 180; val b = pitch * PI / 180; val r = roll * PI / 180
        val view = doubleArrayOf(sin(a) * cos(b), sin(b), -cos(a) * cos(b))
        val over = doubleArrayOf(-sin(a) * sin(b), cos(b), cos(a) * sin(b)); val right = doubleArrayOf(cos(a), 0.0, sin(a))
        ns += 33_000_000
        steps.at(floatArrayOf(x.toFloat(), y.toFloat(), z.toFloat()), FloatArray(3) { view[it].toFloat() }, FloatArray(3) { (over[it] * cos(r) + right[it] * sin(r)).toFloat() }, ns)
    }
    private fun expect(side: Double, up: Double, ahead: Double) { assertEquals(side, steps.side, 0.002); assertEquals(up, steps.up, 0.002); assertEquals(ahead, steps.ahead, 0.002) }

    @Test fun stepsCountFromTheWayThePhoneIsHeld() {
        for (pitch in listOf(0.0, -60.0, -90.0, 45.0, 88.0)) for (yaw in listOf(0.0, 90.0, 215.0)) {
            steps.lost(); val (s, u, a) = Triple(steps.side, steps.up, steps.ahead); val w = yaw * PI / 180
            at(0.0, 0.0, 0.0, yaw, pitch)
            for (i in 1..20) at((0.05 * sin(w) + 0.02 * cos(w)) * i, -0.01 * i, (-0.05 * cos(w) + 0.02 * sin(w)) * i, yaw, pitch)
            expect(s + 0.4, u - 0.2, a + 1.0)
        }
    }

    @Test fun leaningThePhoneChangesNothing() {
        for (roll in listOf(-90.0, 30.0, 90.0)) { steps.lost(); val a = steps.ahead; val s = steps.side; at(0.0, 0.0, 0.0, roll = roll); at(0.02, 0.0, -0.1, roll = roll); assertEquals(a + 0.1, steps.ahead, 0.002); assertEquals(s + 0.02, steps.side, 0.002) }
    }

    @Test fun leapsAndGapsDoNotCount() {
        at(0.0, 0.0, 0.0); at(0.0, 0.0, -1.0) // it recognised the room
        expect(0.0, 0.0, 0.0)
        at(0.0, 0.0, -1.1); expect(0.0, 0.0, 0.1)
        steps.lost(); at(3.0, 0.0, 0.0); expect(0.0, 0.0, 0.1)
        steps.scale = 2.0; at(3.0, 0.1, 0.0); expect(0.0, 0.2, 0.1)
    }
}
