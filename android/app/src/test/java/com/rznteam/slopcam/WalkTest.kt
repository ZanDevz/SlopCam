package com.rznteam.slopcam

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.abs

class WalkTest {
    private val rise = Rise()
    private var ns = 0L
    private fun at(x: Double, y: Double, z: Double) { ns += 33_000_000; rise.at(floatArrayOf(x.toFloat(), y.toFloat(), z.toFloat()), ns) }

    @Test fun onlyUpAndDownCount() {
        at(0.0, 0.0, 0.0)
        for (i in 1..40) at(0.05 * i, 0.0, -0.04 * i) // walks two metres
        assertEquals(0.0, rise.up, 0.001)
        for (i in 1..20) at(2.0, -0.025 * i, -1.6) // crouches
        assertEquals(-0.5, rise.up, 0.002)
        for (i in 1..24) at(2.0, -0.5 + 0.025 * i, -1.6) // up again, and on tiptoe
        assertEquals(0.1, rise.up, 0.002)
        assertEquals(0.1, rise.step(0.008, null), 0.002)
    }

    @Test fun leapsAndGapsDoNotCount() {
        at(0.0, 0.0, 0.0); at(0.0, 1.0, 0.0) // it recognised the room
        assertEquals(0.0, rise.up, 0.001)
        at(0.0, 1.1, 0.0); assertEquals(0.1, rise.up, 0.002)
        rise.lost(); at(0.0, 3.0, 0.0); assertEquals(0.1, rise.up, 0.002)
        rise.scale = 2.0; at(0.0, 3.1, 0.0); assertEquals(0.3, rise.up, 0.002)
    }

    @Test fun slowGoesAsFarOnlyLaterAndWithoutAJump() {
        at(0.0, 0.0, 0.0)
        for (i in 1..20) at(0.0, -0.025 * i, 0.0)
        var before = 0.0; var fastest = 0.0
        fun run(seconds: Double, slow: Double?) { repeat((seconds / 0.008).toInt()) { val now = rise.step(0.008, slow); fastest = maxOf(fastest, abs(now - before) / 0.008); before = now } }
        run(1.0, 0.25)
        assertEquals("a quarter of the speed", -0.25, before, 0.02); assertTrue("$fastest m/s", fastest < 0.26)
        run(3.0, 0.25); assertEquals(-0.5, before, 0.005)
        for (i in 1..20) at(0.0, -0.5 + 0.025 * i, 0.0)
        run(0.5, 0.25); fastest = 0.0; run(1.0, null)
        assertEquals("all the way once Slow is off", 0.0, before, 0.001); assertTrue("no jump: $fastest m/s", fastest < 3)
    }
}
