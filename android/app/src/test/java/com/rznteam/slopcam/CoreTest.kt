package com.rznteam.slopcam

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.sin
import kotlin.math.sqrt

class CoreTest {
    private fun ByteArray.hex() = joinToString("") { "%02x".format(it) }
    private val key = ByteArray(16) { it.toByte() }
    private val keys = SessionKeys(ByteArray(16) { 0x66 }, key, ByteArray(16) { 0x11 }, ByteArray(16) { 0x22 }, ByteArray(65) { 0x33 }, ByteArray(65) { 0x44 }, ByteArray(32) { 0x55 })

    // The expected values come from a separate Node.js implementation; the PC's tests check the same ones.
    @Test fun protocolMatchesTheReferenceVectors() {
        assertEquals("0a2805ed30cebd8e68adcfca09c06c3aa181b7bc31d2a8b7a39c70d43240fd3d", keys.clientProof.hex())
        assertEquals("4a357a930ca67711455db25c4e1ac00bbf402161246a4989982280790aef91a9", keys.serverProof.hex())
        val sender = UdpCipher(keys.udpUp, keys.sessionId)
        val state = ControlState(3, ControlState.AIM or ControlState.WALK or ControlState.HOLD_RIGHT, 12.5f, -7.25f, 0.5f, -1f, 0f, 3f, Pose(-20f, 0.01f, -0.02f, 0.03f), 0.25f, 1.5f, -0.25f, 2.75f)
        repeat(5) { sender.seal(1, state.bytes()) }
        val packet = sender.seal(UdpCipher.CONTROL, state.bytes())
        assertEquals("534301bf991575000000059d9d65828679bbedcf9d4a3a84c957f9bf5f67159e22b81e54d8888dd20dbfe856bd0ed5b7a08c982eff74926a03918930283b0bb0c6153c0196f7655d7b90d73ebad453a2783492852d54", packet.hex())
        val mark = "534305bf991575000000096eac89b0237983bf33d1762fcbaab49d5b9e32f88f76a87cb1dea90c6afbbd9109".chunked(2).map { it.toInt(16).toByte() }.toByteArray()
        val m = UdpCipher(keys.udpDown, keys.sessionId).open(mark, mark.size)!!
        assertEquals(UdpCipher.TRACK to 9L, m.kind to m.seq)
        assertEquals(Box(0.25f, 0.625f, 0.1f, 0.2f, true), Box.parse(m.content))
        assertEquals("3e8000003f2000003dcccccd3e4ccccd", Box(0.25f, 0.625f, 0.1f, 0.2f).bytes().hex())
        assertNull(Box.parse(ByteArray(17))); assertNull(Box.parse(ByteArray(16)))
        val opened = UdpCipher(keys.udpUp, keys.sessionId).open(packet, packet.size)!!
        assertEquals(5L, opened.seq); assertArrayEquals(state.bytes(), opened.content)
        for (i in packet.indices) assertNull(UdpCipher(keys.udpUp, keys.sessionId).open(packet.clone().also { it[i] = (it[i].toInt() xor 0x40).toByte() }, packet.size))
        assertNull(UdpCipher(keys.udpDown, keys.sessionId).open(packet, packet.size))
        assertEquals("2a73ae3953b82327ee96bca8997b9a51", keys.identity.id.hex()); assertEquals("51c8bd4676c51b067fabbc00796579ba", keys.identity.key.hex())
        assertEquals(keys.identity.toString(), Identity.parse(keys.identity.toString()).toString())
        for (bad in listOf(null, "", "12", "zz".repeat(32), "1".repeat(63))) assertNull(Identity.parse(bad))
        val records = RecordCipher(keys.clientToServer)
        records.seal(2, ByteArray(0))
        assertEquals("000000132f556011e617cd79301a99b0af0baec2b387fc", records.seal(2, byteArrayOf(0xAA.toByte(), 0xBB.toByte())).hex())
    }

    @Test fun oneTimeKeysAgreeAndBadPointsAreRefused() {
        val a = Ephemeral(); val b = Ephemeral()
        assertArrayEquals(a.agree(b.public), b.agree(a.public))
        val bad = b.public.clone().also { it[40] = (it[40].toInt() xor 1).toByte() }
        for (p in listOf(bad, ByteArray(65), ByteArray(65) { if (it == 0) 4 else 0 }, ByteArray(65) { if (it == 0) 4 else -1 }))
            try { a.agree(p); org.junit.Assert.fail("accepted a bad point") } catch (_: java.security.GeneralSecurityException) { }
    }

    @Test fun readsOnlyProperPairingCodes() {
        val good = "slopcam://pair?v=1&h=192.168.1.5,10.0.0.2&p=47800&k=AAECAwQFBgcICQoLDA0ODw&n=PC%20Studio"
        val p = Pairing.parse(good)!!
        assertEquals(listOf("192.168.1.5", "10.0.0.2"), p.hosts)
        assertEquals("PC Studio", p.name)
        assertArrayEquals(key, p.key)
        assertNull(Pairing.parse("https://example.com/?v=1&h=1.2.3.4&p=1&k=AAECAwQFBgcICQoLDA0ODw"))
        assertNull(Pairing.parse(good.replace("v=1", "v=2")))
        assertNull(Pairing.parse(good.replace("AAECAwQFBgcICQoLDA0ODw", "AAEC")))
        assertNull(Pairing.parse(good.replace("AAECAwQFBgcICQoLDA0ODw", "%%%")))
        assertNull(Pairing.parse(good.replace("192.168.1.5,10.0.0.2", "evil.example")))
        assertNull("the internet is off limits", Pairing.parse(good.replace("192.168.1.5,10.0.0.2", "8.8.8.8")))
        assertNull(Pairing.parse(good.replace("192.168.1.5,10.0.0.2", "192.168.1.999")))
        assertNull(Pairing.parse(good.replace("47800", "99999")))
    }

    private fun engine() = MotionEngine().apply { gyroOn = true; stabilizer = 0f }

    /** Turns the phone at 90 degrees per second for one second around an axis given in its own frame. */
    private fun MotionEngine.turn(axis: DoubleArray, up: DoubleArray) {
        for (i in 0..200) onGyro((axis[0] * PI / 2).toFloat(), (axis[1] * PI / 2).toFloat(), (axis[2] * PI / 2).toFloat(),
            (up[0] * 9.81).toFloat(), (up[1] * 9.81).toFloat(), (up[2] * 9.81).toFloat(), 1_000_000_000L + i * 5_000_000L)
    }
    private fun MotionEngine.settle(seconds: Double = 0.1): MotionEngine.Output {
        var o = step(1 / 120.0, 0f)
        repeat((seconds * 120).toInt()) { o = step(1 / 120.0, 0f) }
        return o
    }

    @Test fun turningThePhoneTurnsTheCameraHoweverItIsHeld() {
        val portrait = doubleArrayOf(0.0, 1.0, 0.0)
        val landscape = doubleArrayOf(1.0, 0.0, 0.0)
        val tilted = doubleArrayOf(sin(0.6), cos(0.6), 0.0)
        val lookingDown = doubleArrayOf(0.0, cos(0.7), sin(0.7))
        for (up in listOf(portrait, landscape, tilted, lookingDown)) {
            val right = engine().apply { turn(up.map { -it }.toDoubleArray(), up) }.settle() // clockwise from above
            assertEquals(90f, right.yaw, 0.1f)
            assertEquals(0f, right.pitch, 0.1f)
        }
        // Tipping the top of the phone back, around its level sideways axis, looks up.
        for (onItsSide in listOf(false, true)) {
            val up = held(0.0, degrees = 80.0, onItsSide = onItsSide) { doubleArrayOf(1.0, 0.0, 0.0) }
            assertEquals(bent(70.0) - bent(-10.0), up.pitch, 1f); assertEquals(0f, up.yaw, 0.5f)
        }
    }

    @Test fun rollingThePhoneDoesNotTurnTheCamera() {
        for (back in listOf(0.0, 15.0, 30.0)) {
            val o = held(back) { doubleArrayOf(0.0, 0.0, -1.0) }
            assertEquals(0f, o.yaw, 1f); assertEquals(0f, o.pitch, 1f)
            assertEquals("but tilts it, leaned back $back", 35f, o.pose.angle, 5f)
        }
    }

    /** Holds the phone leaned back by [back] and to the side by [side], and turns it at 60 degrees a second about [axis]. */
    private fun held(back: Double, side: Double = 0.0, degrees: Double = 40.0, noise: Double = 0.0, onItsSide: Boolean = false, axis: (DoubleArray) -> DoubleArray): MotionEngine.Output {
        val m = engine().apply { gyroGain = 1f }
        val b = Math.toRadians(back); val s = Math.toRadians(side); val r = java.util.Random(3)
        var u = doubleArrayOf(-sin(s), cos(s) * cos(b), cos(s) * sin(b)); var t = 1_000_000_000L
        fun feed(w: DoubleArray) {
            t += 5_000_000
            val d = 0.005 // "up" stays where it is while the phone turns under it
            repeat(10) { val (x, y, z) = u; u = doubleArrayOf(x + (y * w[2] - z * w[1]) * d / 10, y + (z * w[0] - x * w[2]) * d / 10, z + (x * w[1] - y * w[0]) * d / 10); val n = sqrt(u.sumOf { it * it }); u = u.map { it / n }.toDoubleArray() }
            fun n() = r.nextGaussian() * noise
            fun send(x: Double, y: Double) = if (onItsSide) y to -x else x to y
            val (wx, wy) = send(w[0], w[1]); val (gx, gy) = send(u[0] * 9.81 + n(), u[1] * 9.81 + n())
            m.onGyro(wx.toFloat(), wy.toFloat(), w[2].toFloat(), gx.toFloat(), gy.toFloat(), (u[2] * 9.81 + n()).toFloat(), t)
        }
        repeat(20) { feed(DoubleArray(3)) }
        repeat((degrees / 0.3).toInt()) { feed(axis(u).map { it * PI / 3 }.toDoubleArray()) }
        return m.settle(1.0)
    }

    @Test fun rightIsRightAndUpIsUpHoweverThePhoneIsHeld() {
        for (back in 0..110 step 10) for (side in listOf(0.0, 20.0, -20.0)) {
            val turn = held(back.toDouble(), side, noise = 0.05) { u -> u.map { -it }.toDoubleArray() }
            assertEquals("turned right, leaned back $back, sideways $side", 40f, turn.yaw, 2.5f)
            assertEquals("and not up, leaned back $back, sideways $side", 0f, turn.pitch, 2f)
        }
        for (back in 0..110 step 10) {
            val nod = held(back.toDouble()) { doubleArrayOf(1.0, 0.0, 0.0) }
            assertEquals("tipped up, leaned back $back", 40f, nod.pitch, 1f)
            assertEquals("and not aside, leaned back $back", 0f, nod.yaw, 1f)
            assertEquals(0f, nod.pose.angle, 0.5f)
        }
    }

    @Test fun lyingInTheLapDoesNotTiltTheCamera() {
        for (side in listOf(25.0, -25.0)) assertEquals(0f, held(80.0, side) { DoubleArray(3) }.pose.angle, 0.5f)
        assertTrue("standing, the same lean does", held(10.0, 25.0) { DoubleArray(3) }.pose.angle > 15)
    }

    /** The phone at rest, leaned back by [back] degrees; standing past upright is negative. */
    private fun MotionEngine.rest(back: Double, seconds: Double = 0.5) {
        val b = Math.toRadians(back)
        repeat((seconds * 200).toInt()) { clock += 5_000_000; onGyro(0f, 0f, 0f, 0f, (cos(b) * 9.81).toFloat(), (sin(b) * 9.81).toFloat(), clock) }
    }
    /** Tips the phone from one rest to another at 120 degrees a second. */
    private fun MotionEngine.tip(from: Double, to: Double) {
        val n = (abs(to - from) / 0.6).toInt(); val w = (if (to < from) 1 else -1) * Math.toRadians(120.0)
        for (i in 1..n) { val b = Math.toRadians(from + (to - from) * i / n); clock += 5_000_000; onGyro(w.toFloat(), 0f, 0f, 0f, (cos(b) * 9.81).toFloat(), (sin(b) * 9.81).toFloat(), clock) }
    }
    private var clock = 1_000_000_000L
    private fun bent(d: Double) = (87 * sin((d / 87).coerceIn(-Math.PI / 2, Math.PI / 2))).toFloat()
    private val start = -10f // how a freecam usually looks when it is switched on

    @Test fun anUprightPhoneLooksStraightAheadWhereverItWasWhenTheFreecamStarted() {
        // It used to be that the way of holding it at the start counted as level. Stood up later, the camera then looked at the sky.
        for (began in listOf(90.0, 68.0, 50.0, 30.0, 0.0, -55.0)) for (gain in listOf(1f, 1.3f)) {
            val m = engine().apply { gyroGain = gain }
            m.rest(began); m.reset(); m.rest(began, 0.01)
            assertEquals("no jump at first", 0f, m.step(1 / 120.0, 0f).pitch, 2.5f)
            m.rest(began)
            assertEquals("looks where it points, begun at $began", bent(-began * gain), m.settle(3.0).pitch + start, 1f)
            m.tip(began, 0.0)
            assertEquals("upright is straight ahead, begun at $began", 0f, m.settle(3.0).pitch + start, 1f)
            m.tip(0.0, -30.0)
            assertEquals("30 up", bent(30.0 * gain), m.settle(1.0).pitch + start, 1f)
            m.tip(-30.0, 40.0)
            assertEquals("40 down", bent(-40.0 * gain), m.settle(1.0).pitch + start, 1.5f)
        }
    }

    @Test fun aQuickGyroTurnsFasterButStillAnswersAllTheWayDownAndUp() {
        // On 1 January, with the gyro at 2.5x, the camera stood at one of its ends 62 % of the time.
        val m = engine().apply { gyroGain = 2.545f }
        m.rest(0.0); m.reset(); m.rest(0.0); m.settle(3.0)
        for (way in listOf(1, -1)) {
            var before = 0f
            for (back in listOf(30, 50, 70, 85)) { m.tip(if (back == 30) 0.0 else way * (back - if (back == 85) 15.0 else 20.0), way * back.toDouble())
                val now = abs(m.settle(1.0).pitch + start); assertTrue("moves on at $back: $before to $now", now - before > 3f); before = now }
            assertTrue("and gets there: $before", before > 80f)
            m.tip(way * 85.0, way * 70.0)
            assertTrue("comes back at once", before - abs(m.settle(1.0).pitch + start) > 3f)
            m.tip(way * 70.0, 0.0)
            assertEquals("upright is straight ahead", 0f, m.settle(1.0).pitch + start, 1f)
        }
        val turned = engine().apply { gyroGain = 2.5f; turn(doubleArrayOf(0.0, -1.0, 0.0), doubleArrayOf(0.0, 1.0, 0.0)) }.settle().yaw
        assertEquals("the whole speed counts sideways", 225f, turned, 0.5f)
    }

    @Test fun aFingerNudgesTheHeightButUprightStaysStraight() {
        val m = engine().apply { gyroGain = 1f }
        m.rest(0.0); m.reset(); m.rest(0.0); m.settle(3.0)
        m.drag(0f, 25f); m.release(0f, 0f); m.rest(0.0)
        assertEquals("stays while the phone rests", 25f, m.settle(2.0).pitch + start, 1f)
        for (i in 1..3) { m.tip(0.0, 40.0); m.tip(40.0, -40.0); m.tip(-40.0, 0.0) }
        assertEquals(0f, m.settle(2.0).pitch + start, 2f)
    }

    @Test fun switchingTheGyroOffAndOnKeepsUprightStraight() {
        val m = engine().apply { gyroGain = 1f }
        m.rest(0.0); m.reset(); m.rest(0.0); m.settle(3.0)
        m.gyroOn = false; m.tip(0.0, 50.0); m.settle(1.0)
        m.gyroOn = true; m.straightAhead(); m.rest(50.0)
        assertEquals(bent(-50.0), m.settle(3.0).pitch + start, 1f)
        m.tip(50.0, 0.0)
        assertEquals(0f, m.settle(2.0).pitch + start, 1f)
    }

    @Test fun afterFollowingSomethingItFindsBackWhileThePhoneMoves() {
        val m = engine().apply { gyroGain = 1f }
        m.rest(0.0); m.reset(); m.rest(0.0); m.settle(3.0)
        m.follow(); m.rest(0.0); m.land(40f, -20f); m.rest(0.0)
        assertEquals("rests on what it followed", -20f, m.settle(2.0).pitch, 1f)
        for (i in 1..3) { m.tip(0.0, 40.0); m.tip(40.0, -40.0); m.tip(-40.0, 0.0) }
        assertEquals("upright is straight ahead again", 0f, m.settle(2.0).pitch + start, 2f)
    }

    @Test fun theCameraAnswersAllTheWayUpAndDown() {
        // As held on 31 December: 53 to 65 degrees up for a long time. With a hard end nothing moved there.
        for (gain in listOf(1f, 1.3f)) {
            val m = engine().apply { gyroGain = gain }
            m.rest(15.0); m.reset(); m.rest(15.0); m.settle(3.0)
            var at = 15.0; var before = m.settle(0.5).pitch
            for (next in listOf(-20.0, -40.0, -55.0, -65.0, -75.0)) {
                m.tip(at, next); at = next
                val now = m.settle(1.0).pitch
                assertTrue("still moves at $next with gain $gain: ${now - before}", now - before > 1.5f); before = now
            }
        }
    }

    @Test fun pastStraightUpItWaitsAndComesBackInTheSamePlace() {
        val m = engine().apply { gyroGain = 1.3f }
        m.rest(15.0); m.reset(); m.rest(15.0); m.settle(3.0)
        m.tip(15.0, -100.0)
        assertEquals(87f, m.settle(1.0).pitch + start, 0.5f)
        m.tip(-100.0, 0.0)
        assertEquals("upright is level again", 0f, m.settle(1.0).pitch + start, 1.5f)
    }

    @Test fun centerMakesAnyWayOfHoldingItTheStart() {
        val m = engine().apply { gyroGain = 1f }
        m.rest(85.0); m.reset(); m.rest(85.0); m.settle(3.0)
        assertTrue("says how to hold it", run { m.settle(6.0); m.heldOddly() })
        m.center()
        assertEquals("looks straight ahead", 0f, m.settle(2.0).pitch + start, 0.5f)
        m.rest(85.0); m.tip(85.0, 65.0)
        assertEquals("and goes on from there", bent(20.0), m.settle(1.0).pitch + start, 1f)
    }

    @Test fun aGameThatWasAwayFindsItsCameraWhereItWas() {
        val m = engine().apply { gyroGain = 1f }
        m.rest(15.0); m.reset(); m.rest(15.0); m.settle(3.0)
        m.tip(15.0, 45.0); m.drag(50f, 0f); m.release(0f, 0f)
        val before = m.settle(1.0)
        m.tip(45.0, 15.0) // meanwhile
        m.settle(1.0)
        m.resume(before.yaw, before.pitch)
        val after = m.step(1 / 120.0, 0f)
        assertEquals(before.yaw, after.yaw, 0.1f); assertEquals(before.pitch, after.pitch, 1.5f)
        assertEquals("then it goes to where the phone points", bent(-15.0), m.settle(3.0).pitch + start, 1f)
        assertEquals(before.yaw, m.settle(0.1).yaw, 0.1f)
    }

    @Test fun leaningFarOverIsATiltAndNotAFall() {
        // 22:40:27 on 31 December: leaned back 30 degrees and rolled past 90, the camera dropped by 55 degrees and the tilt was gone.
        val m = engine(); val b = Math.toRadians(30.0); m.rest(30.0); m.reset(); m.rest(30.0); m.settle(2.0)
        fun roll(from: Int, to: Int) { for (i in 1..80) { val a = Math.toRadians(from + (to - from) * i / 80.0); clock += 5_000_000
            m.onGyro(0f, 0f, (-Math.toRadians((to - from) / 0.4)).toFloat(), (-sin(a) * cos(b) * 9.81).toFloat(), (cos(a) * cos(b) * 9.81).toFloat(), (sin(b) * 9.81).toFloat(), clock)
            val o = m.step(0.005, 0f); assertEquals("pitch at $i", bent(-30.0), o.pitch + start, 6f) } }
        roll(0, 95)
        assertEquals("leans as far as the phone", 95f, m.settle(0.6).pose.angle, 2f)
        roll(95, 0)
        assertEquals(0f, m.settle(0.5).pose.angle, 0.5f)
    }

    @Test fun aPhoneLeanedFarBackStillTilts() {
        fun lean(back: Double, side: Double): Float {
            val b = Math.toRadians(back); val s = Math.toRadians(side)
            return MotionEngine().apply { onGravity((-sin(s) * 9.81).toFloat(), (cos(s) * cos(b) * 9.81).toFloat(), (cos(s) * sin(b) * 9.81).toFloat()) }.settle(1.0).pose.angle
        }
        for (back in listOf(50.0, 60.0, 68.0)) {
            assertTrue("a tilt at $back: ${lean(back, 35.0)}", lean(back, 35.0) > 18f && lean(back, -35.0) < -18f)
            assertEquals("not the usual wobble at $back", 0f, lean(back, 5.0), 1f)
        }
        assertEquals("on the table it does not", 0f, lean(89.0, 20.0), 0.5f)
    }

    @Test fun centerNeverJerksHoweverStrongTheStabilizer() {
        for (strength in listOf(0f, 0.1f, 1f)) {
            val m = MotionEngine().apply { stabilizer = strength }
            m.drag(80f, 40f); m.release(0f, 0f); m.settle(6.0)
            m.center()
            val path = List(400) { m.step(1 / 120.0, 0f) }
            assertTrue("strength $strength", path.zipWithNext { a, b -> b.yaw <= a.yaw + 0.01f && b.pitch <= a.pitch + 0.01f }.all { it })
            assertEquals(0f, path.last().yaw, 0.2f)
        }
    }

    @Test fun lookingUpEndsBeforeThePictureSpins() {
        assertTrue(held(90.0, degrees = 170.0) { doubleArrayOf(1.0, 0.0, 0.0) }.pitch + start <= 87.01f)
    }

    @Test fun theZoomOfThePcMouseShows() {
        val m = MotionEngine()
        m.zoomTo(2f); m.settle(2.0)
        m.zoomedOnPc(0.5)
        assertEquals("shows both", 2f * sqrt(2f), m.zoomFactor(), 0.01f)
        assertEquals("but asks the PC only for its own part", 1f, m.settle(1.0).zoom, 0.01f)
        m.zoomTo(1f); m.settle(2.0)
        assertEquals("1x is 1x again", 1f, m.zoomFactor(), 0.01f)
        assertEquals(-0.5f, m.settle(0.1).zoom, 0.01f)
    }

    @Test fun aLensIsReachedWhateverThePcSaysMeanwhile() {
        // 3x, then .5x: when the PC's count arrived on the way, the zoom used to stop right there, often near 1x.
        for (after in listOf(5, 20, 40)) {
            val m = MotionEngine()
            m.zoomedOnPc(0.2); m.zoomTo(3f); m.settle(2.0); assertEquals(3f, m.zoomFactor(), 0.01f)
            m.zoomTo(0.5f); repeat(after) { m.step(1 / 120.0, 0f) }
            m.zoomedOnPc(0.0); repeat(5) { m.step(1 / 120.0, 0f) }; m.zoomedOnPc(-0.1)
            assertEquals(0.5f, m.settle(2.0).let { m.zoomFactor() }, 0.005f)
            m.zoomedOnPc(0.4); assertEquals("a wheel turned later still shows", 0.5f * Math.pow(2.0, 0.5).toFloat(), m.settle(1.0).let { m.zoomFactor() }, 0.01f)
        }
    }

    @Test fun worksWithoutGyro() {
        val m = MotionEngine().apply { stabilizer = 0f }
        m.turn(doubleArrayOf(0.0, 1.0, 0.0), doubleArrayOf(0.0, 1.0, 0.0)) // ignored: the gyro is off
        assertFalse(m.settle(1.0).aiming)
        m.drag(10f, 5f)
        val held = m.settle()
        assertEquals(10f, held.yaw, 0.01f); assertEquals(5f, held.pitch, 0.01f); assertTrue(held.aiming)
        m.release(50f, 0f)
        val glided = m.settle(2.0)
        assertEquals(10f + 50f * 0.28f, glided.yaw, 0.8f) // coasts, then stops
        assertFalse(glided.aiming)
    }

    @Test fun centerReturnsSmoothlyToTheStart() {
        val m = MotionEngine().apply { stabilizer = 0f }
        m.drag(90f, -20f); m.release(0f, 0f); m.settle()
        m.center()
        val first = m.step(1 / 120.0, 0f)
        assertTrue("no jump, was ${first.yaw}", first.yaw > 80f)
        val end = m.settle(2.0)
        assertEquals(0f, end.yaw, 0.01f); assertEquals("straight ahead", 0f, end.pitch + start, 0.05f)
    }

    /** A quick swing around several axes at once, with "up" coming 52 ms late as on a real phone, or right on time. */
    @Test fun aLateGravitySensorDoesNotBendTheMovement() {
        fun swing(lateBy: Int): List<MotionEngine.Output> {
            val m = MotionEngine().apply { stabilizer = 0f; gyroOn = true }
            val dt = 1 / 480.0; val seen = ArrayDeque<DoubleArray>(); var t = 1_000_000_000L
            var up = doubleArrayOf(0.0, 9.81 * cos(0.6), -9.81 * sin(0.6))
            return List(960) { i ->
                val w = doubleArrayOf(2.0 * sin(2 * PI * i * dt), 3.0 * sin(2 * PI * i * dt + 1), 2.5 * sin(3 * PI * i * dt))
                up = doubleArrayOf(up[0] + (up[1] * w[2] - up[2] * w[1]) * dt, up[1] + (up[2] * w[0] - up[0] * w[2]) * dt, up[2] + (up[0] * w[1] - up[1] * w[0]) * dt)
                seen.addLast(up); if (seen.size > lateBy + 1) seen.removeFirst()
                val g = seen.first(); t += (dt * 1e9).toLong()
                m.onGyro(w[0].toFloat(), w[1].toFloat(), w[2].toFloat(), g[0].toFloat(), g[1].toFloat(), g[2].toFloat(), t)
                m.step(dt, 0f)
            }
        }
        val off = swing(25).zip(swing(0)) { a, b -> maxOf(abs(a.yaw - b.yaw), abs(a.pitch - b.pitch), abs(a.pose.angle - b.pose.angle)) }.max()
        assertTrue("off by $off degrees", off < 5)
    }

    @Test fun testTurnIsExact() {
        val m = MotionEngine().apply { stabilizer = 0f }
        m.turnBy(90.0)
        var last = 0f; var biggest = 0f
        repeat(300) { val y = m.step(1 / 120.0, 0f).yaw; biggest = maxOf(biggest, abs(y - last)); last = y }
        assertEquals(90f, last, 0.01f)
        assertTrue("biggest step was $biggest", biggest < 10f)
    }

    @Test fun joystickTurnsEvenlyAndAtOnceWhateverTheStabilizer() {
        fun way(strength: Float): List<Float> { val m = MotionEngine().apply { stabilizer = strength; stickX = 0.5f }; return List(120) { m.step(1 / 120.0, 0f).yaw } }
        val free = way(0f); val steady = way(1f)
        for (i in free.indices) assertEquals("after ${i / 120f} s", free[i], steady[i], 0.05f)
        assertTrue("full speed within 0.3 s", (free[40] - free[36]) > (free[119] - free[115]) * 0.95f)
    }

    @Test fun centerCountsAsANewStart() {
        val m = MotionEngine(); val before = m.step(1 / 120.0, 0f).landings
        m.center(); assertEquals(before + 1, m.step(1 / 120.0, 0f).landings)
    }

    @Test fun stabilizerRemovesTremorButKeepsTheMove() {
        fun wobble(strength: Float): Float {
            val m = MotionEngine().apply { stabilizer = strength }
            var min = Float.MAX_VALUE; var max = -Float.MAX_VALUE
            for (i in 0 until 480) {
                m.drag((0.5 * (sin(2 * PI * 8 * (i + 1) / 120) - sin(2 * PI * 8 * i / 120))).toFloat(), 0f)
                val y = m.step(1 / 120.0, 0f).yaw
                if (i > 240) { min = minOf(min, y); max = maxOf(max, y) }
            }
            return max - min
        }
        assertTrue(wobble(0.6f) < wobble(0f) * 0.1f)
        // A real hand: it trembles in every direction while it holds the phone still.
        fun trembles(strength: Float): Float {
            val m = MotionEngine().apply { gyroOn = true; gyroGain = 1f; stabilizer = strength }; val r = java.util.Random(5); val path = ArrayList<MotionEngine.Output>()
            for (i in 0 until 1600) {
                val t = i / 200.0; clock += 5_000_000
                fun rate(hz: Double, degrees: Double, phase: Double) = Math.toRadians(degrees) * 2 * PI * hz * cos(2 * PI * hz * t + phase)
                m.onGyro((rate(8.5, 0.12, 0.0) + rate(2.3, 0.35, 1.0)).toFloat(), (rate(9.5, 0.12, 2.0) + rate(1.9, 0.35, 0.5)).toFloat(), rate(8.0, 0.2, 1.0).toFloat(), (r.nextGaussian() * 0.05).toFloat(), 9.81f, 0f, clock)
                if (i % 5 < 3) path += m.step(1 / 120.0, 0f)
            }
            return path.drop(480).zipWithNext { a, b -> maxOf(abs(a.yaw - b.yaw), abs(a.pitch - b.pitch)) * 120 }.average().toFloat()
        }
        assertTrue("the view wobbles at ${trembles(0.6f)} instead of ${trembles(0f)} degrees a second", trembles(0.6f) < trembles(0f) * 0.32f) // more would hold back slow pans, which then leap
        val m = MotionEngine().apply { stabilizer = 1f }
        m.drag(45f, 0f); m.release(0f, 0f)
        assertEquals(45f, m.settle(8.0).yaw, 0.1f)
    }

    @Test fun everyShakeShowsStaysInItsRoomAndStops() {
        for (kind in Shake.entries.drop(1)) for (forward in listOf(0f, 1f)) {
            val m = MotionEngine().apply { shake = kind; shakeAmount = 0.5f }
            val path = List(2400) { m.step(1 / 120.0, forward) }
            val pixels = (path.maxOf { it.pose.y } - path.minOf { it.pose.y }) * 1920
            assertTrue("$kind moves a 1920 high picture by $pixels", pixels in (if (kind == Shake.CAR && forward == 0f) 5f else 40f)..180f) // a car that stands only hums
            assertTrue("$kind drifts", abs(List(24000) { m.step(1 / 120.0, forward).pose.y }.average()) < 0.002)
            assertTrue("no edge shows", path.all { abs(it.pose.x) <= it.pose.room && abs(it.pose.y) <= it.pose.room && it.pose.room < 0.11f })
            assertTrue("the game is left alone", path.all { it.yaw == 0f && it.pitch == 0f && !it.aiming } || path.drop(120).none { it.aiming })
            m.shake = Shake.OFF
            assertEquals(Pose(), m.settle(6.0).pose.let { if (abs(it.angle) < 0.001f && abs(it.x) + abs(it.y) < 1e-5f) Pose(room = it.room) else it })
        }
        val m = MotionEngine().apply { hit() }
        val path = List(60) { m.step(1 / 120.0, 0f).pose }
        assertTrue("an impact is a jolt", path.maxOf { abs(it.y) } > 0.03f && path.maxOf { abs(it.angle) } > 2f)
        assertEquals(0f, m.settle(3.0).pose.y, 1e-4f)
    }

    private fun span(kind: Shake, move: Float, of: (Pose) -> Float): Float {
        val m = MotionEngine().apply { shake = kind; shakeAmount = 0.5f }
        val path = List(3600) { of(m.step(1 / 120.0, move).pose) }.drop(240)
        return path.max() - path.min()
    }

    @Test fun walkingAndDrivingOnlyShakeOnTheMove() {
        for (kind in listOf(Shake.WALK, Shake.CAR)) {
            val moving = span(kind, 1f) { it.y }; val still = span(kind, 0f) { it.y }
            assertTrue("$kind: $moving on the move, $still standing", moving > still * 1.8f)
            assertTrue("mostly up and down", moving > span(kind, 1f) { it.x } * 1.2f)
        }
        assertTrue("slow steps are smaller", span(Shake.WALK, 0.35f) { it.y } < span(Shake.WALK, 1f) { it.y } * 0.85f)
        // A walker takes about two steps a second, and none while standing.
        fun steps(move: Float): Int {
            val m = MotionEngine().apply { shake = Shake.WALK }
            m.step(1.0, move); val path = List(1200) { m.step(1 / 120.0, move).pose.y }.windowed(20) { it.average() }
            return path.windowed(3).count { (a, b, c) -> b < a && b <= c }
        }
        assertTrue("${steps(1f)} steps in ten seconds", steps(1f) in 17..24)
    }

    @Test fun aCarLeansOutwardsInABendAndDipsWhenItBrakes() {
        val m = MotionEngine().apply { shake = Shake.CAR; stickX = 1f }
        repeat(360) { m.step(1 / 120.0, 1f) }
        val right = List(240) { m.step(1 / 120.0, 1f).pose.angle }.average()
        m.stickX = -1f; repeat(360) { m.step(1 / 120.0, 1f) }
        val left = List(240) { m.step(1 / 120.0, 1f).pose.angle }.average()
        assertTrue("right bend $right, left bend $left", right < -1.5 && left > 1.5)
    }

    @Test fun shakesAreNotCutOffAtTheirLimits() {
        for (kind in Shake.entries.drop(1)) for (move in listOf(0f, 0.3f, 1f)) {
            val m = MotionEngine().apply { shake = kind; shakeAmount = 0.5f }; m.settle(4.0)
            val path = List(36000) { m.step(1 / 120.0, if (it % 1800 < 1500) move else 0f).pose }
            val cut = path.count { abs(it.x) >= it.room - 1e-6f || abs(it.y) >= it.room - 1e-6f } / 360f
            println("SHAKE $kind at $move: right ${"%.1f".format(path.maxOf { abs(it.x) } * 1920)}, down ${"%.1f".format(path.maxOf { abs(it.y) } * 1920)} of 1920 pixels, lean ${"%.1f".format(path.maxOf { abs(it.angle) })}, cut off $cut %")
            assertTrue("$kind is cut off $cut % of the time", cut < 0.4f)
        }
    }

    @Test fun shakesHaveNoJerks() {
        for (kind in Shake.entries.drop(1)) {
            val m = MotionEngine().apply { shake = kind }
            val path = List(3600) { m.step(1 / 60.0, if (it % 600 < 300) 1f else 0f).pose }
            val jump = path.zipWithNext { a, b -> maxOf(abs(b.x - a.x), abs(b.y - a.y)) * 1920 }.max()
            assertTrue("$kind jumps $jump of 1920 pixels in one picture", jump < 16f)
        }
    }

    @Test fun theSecondJoystickTurnsTheCamera() {
        val m = engine()
        assertFalse(engine().apply { gyroOn = false }.let { it.settle(1.0); it.step(0.01, 0f) }.aiming)
        m.stickX = 1f
        val speeds = List(120) { m.step(1 / 120.0, 0f).yaw }.zipWithNext { a, b -> (b - a) * 120 }
        assertTrue("starts softly: ${speeds[1]}", speeds[1] < 15f)
        assertEquals("then turns right steadily", 110f, speeds.last(), 2f)
        m.stickX = 0f
        val rest = List(240) { m.step(1 / 120.0, 0f) }
        assertEquals("and stops", rest[200].yaw, rest.last().yaw, 0.001f)
        assertTrue("without a jolt", rest[1].yaw - rest[0].yaw > 0.5f)
        fun turned(x: Float, y: Float = 0f) = MotionEngine().apply { stickX = x; stickY = y }.settle(0.8)
        assertTrue("a small push is a slow turn: ${turned(0.25f).yaw}", turned(0.25f).yaw in 5f..15f)
        assertEquals("left is left", -turned(0.6f).yaw, turned(-0.6f).yaw, 0.01f)
        assertTrue("up is up", turned(0f, 1f).pitch > 30f && turned(0f, -1f).pitch < -30f)
        assertEquals("nobody pushes exactly sideways", 0f, turned(0.9f, 0.1f).pitch, 0.01f)
        val diagonal = turned(0.7f, 0.7f); assertTrue(diagonal.yaw > 40f && diagonal.pitch > 20f)
        assertTrue("works without a gyro", turned(1f).aiming)
        // And with the gyro: the stick wins while it is pushed, then an upright phone finds its horizon again.
        val both = engine().apply { gyroGain = 1f }; both.rest(0.0); both.reset(); both.rest(0.0); both.settle(3.0)
        both.stickY = 1f; repeat(60) { both.rest(0.0, 1 / 120.0); both.step(1 / 120.0, 0f) }; both.stickY = 0f
        assertTrue("looks up: ${both.settle(1.0).pitch}", both.settle(0.5).pitch + start > 20f)
        for (i in 1..3) { both.tip(0.0, 40.0); both.tip(40.0, -40.0); both.tip(-40.0, 0.0) }
        assertEquals(0f, both.settle(2.0).pitch + start, 2f)
    }

    @Test fun whileThePcFollowsThePhoneDoesNotTurnTheCamera() {
        val up = doubleArrayOf(0.0, 1.0, 0.0)
        val m = engine().apply { turn(doubleArrayOf(0.0, -1.0, 0.0), up) }
        val before = m.settle()
        m.follow(); m.stickX = 1f
        m.turn(doubleArrayOf(0.0, -1.0, 0.0), up); m.drag(30f, 10f); m.release(50f, 0f); m.center()
        val during = m.settle(1.0)
        assertEquals(before.yaw, during.yaw, 0.01f); assertEquals(before.pitch, during.pitch, 0.01f)
        assertTrue("the mouse button stays down", during.aiming)
        m.stickX = 0f
        m.land(120f, 15f)
        val after = m.step(1 / 120.0, 0f)
        assertEquals("told as a new start, or the PC would turn the camera", during.landings + 1, after.landings)
        assertEquals(120f, after.yaw, 0.1f); assertEquals(15f, after.pitch, 0.1f)
        m.turn(doubleArrayOf(0.0, -1.0, 0.0), up)
        val end = m.settle(1.0)
        assertEquals("from there the phone goes on", 210f, end.yaw, 0.5f); assertTrue("and finds back to its own height: ${end.pitch}", end.pitch < 6f)
    }

    @Test fun aPhoneLyingStillDoesNotCreep() {
        val m = engine()
        var t = 1_000_000_000L
        fun still(seconds: Int) = repeat(seconds * 200) { t += 5_000_000; m.onGyro(0f, 0.008f, 0f, 0f, 9.81f, 0f, t) }
        still(10); val a = m.settle().yaw
        still(10); val b = m.settle().yaw
        assertTrue("crept ${b - a} degrees in ten seconds", abs(b - a) < 0.3f) // 4.6 without the correction
    }

    @Test fun stabilizerDoesNotDelayQuickTurns() {
        val m = MotionEngine().apply { gyroOn = true; gyroGain = 1f }
        var late = 0f
        for (i in 0..120) {
            m.onGyro(0f, (-PI / 2).toFloat(), 0f, 0f, 9.81f, 0f, 1_000_000_000L + i * 8_333_333L)
            late = i * 0.75f - m.step(1 / 120.0, 0f).yaw
        }
        assertTrue("trails by $late degrees at 90 degrees per second", late in 0f..2f)
    }

    @Test fun zoomIsOneSmoothMovement() {
        val m = MotionEngine()
        m.zoomTo(3f)
        val path = List(120) { m.step(1 / 120.0, 0f).zoom }
        val steps = path.zipWithNext { a, b -> b - a }
        assertTrue("never backwards or past the goal", steps.all { it >= 0f } && path.last() <= 1.585f)
        assertTrue("starts gently", steps[0] < steps.max() / 2)
        assertEquals(1.585f, path[90], 0.02f)
    }

    @Test fun zoomStopsAndDolly() {
        val m = MotionEngine()
        m.zoomTo(2f); assertEquals("in doublings", 1f, m.settle(2.0).zoom, 0.01f)
        m.zoomTo(0.5f); assertEquals(-1f, m.settle(2.0).zoom, 0.01f)
        m.zoomTo(99f); m.settle(2.0); assertEquals(MotionEngine.MAX_ZOOM, m.zoomFactor(), 0.01f)
        m.zoomTo(2f); m.settle(2.0); m.dolly = true
        repeat(90) { m.step(1 / 120.0, 1f) }
        assertTrue("moving in widens the view", m.zoomFactor() < 1.95f)
    }

    // Video over UDP

    private fun picture(id: Int, key: Boolean, parts: Int, sent: Int) = List(parts) { i ->
        java.nio.ByteBuffer.allocate(VideoReceiver.HEADER + 3).putInt(id).putShort(i.toShort()).putShort(parts.toShort()).put(if (key) 1 else 0)
            .putLong(id * 16_667L).putInt(sent).putShort(608).putShort(1080).put(byteArrayOf(id.toByte(), i.toByte(), 7)).array()
    }

    @Test fun lostPacketsAreAskedForAndPicturesStayInOrder() {
        val out = ArrayList<VideoFrame>()
        val v = VideoReceiver { out += it }
        val packets = (0 until 40).flatMap { picture(it, it == 0, 3, it * 16) }
        val random = java.util.Random(5)
        var asked = 0
        val back = ArrayList<Pair<Double, Int>>() // repairs on their way
        for ((seq, p) in packets.withIndex()) {
            val now = 1000.0 + seq * 5.5
            if (seq == 0 || seq == packets.lastIndex || random.nextInt(100) >= 15) v.onPacket(UdpCipher.VIDEO, seq.toLong(), p, now)
            back.filter { it.first <= now }.forEach { v.onPacket(UdpCipher.VIDEO, it.second.toLong(), packets[it.second], now) }
            back.removeAll { it.first <= now }
            v.report(now)?.let { r -> val b = java.nio.ByteBuffer.wrap(r); val n = b.get(11).toInt(); asked += n; repeat(n) { i -> back += now + 12 to b.getInt(12 + 4 * i) } }
        }
        for (i in 0..60) { val now = 1660.0 + i * 5; back.filter { it.first <= now }.forEach { v.onPacket(UdpCipher.VIDEO, it.second.toLong(), packets[it.second], now) }; back.removeAll { it.first <= now }
            v.report(now)?.let { r -> val b = java.nio.ByteBuffer.wrap(r); repeat(b.get(11).toInt()) { n -> back += now + 12 to b.getInt(12 + 4 * n) } } }
        assertTrue("something was lost", asked > 5)
        assertEquals((0 until 40).map { it * 16_667L }, out.map { it.ptsUs })
        assertArrayEquals(byteArrayOf(3, 0, 7, 3, 1, 7, 3, 2, 7), out[3].data)
        assertEquals(608 to 1080, out[0].width to out[0].height)
    }

    @Test fun aPictureLostForGoodIsReplacedByAFreshStart() {
        val out = ArrayList<VideoFrame>()
        val v = VideoReceiver { out += it }
        var seq = 0L
        fun frame(id: Int, key: Boolean, now: Double) = picture(id, key, 2, now.toInt()).forEach { v.onPacket(UdpCipher.VIDEO, seq++, it, now) }
        fun wantsKey(now: Double) = v.report(now)!![10].toInt() == 1
        frame(0, true, 0.0); frame(1, false, 16.0)
        assertFalse(wantsKey(100.0))
        seq += 2 // picture 2 never arrives
        for (i in 3..55) { frame(i, false, i * 16.0); v.report(i * 16.0) }
        assertEquals(2, out.size)
        assertTrue(wantsKey(950.0))
        frame(56, false, 960.0); frame(57, true, 970.0); frame(58, false, 986.0)
        assertEquals(listOf(0L, 1L, 57L, 58L), out.map { it.ptsUs / 16_667 })
        assertFalse(wantsKey(1100.0))
    }

    @Test fun aHalfSecondHiccupHealsWithoutAFreshStart() {
        val out = ArrayList<VideoFrame>()
        val v = VideoReceiver { out += it }
        val packets = (0 until 60).flatMap { picture(it, it == 0, 2, it * 16) }
        fun take(seq: Int, now: Double) = v.onPacket(UdpCipher.VIDEO, seq.toLong(), packets[seq], now)
        for (seq in 0 until 20) take(seq, seq * 8.0)
        for (seq in 24 until 90) { take(seq, seq * 8.0); v.report(seq * 8.0)?.let { assertEquals(0, it[10].toInt()) } } // 20 to 23 are lost and stay away for half a second
        for (seq in 20 until 24) take(seq, 722.0)
        assertEquals((0 until 45).map { it * 16_667L }, out.map { it.ptsUs })
    }

    @Test fun aBurstAfterAHiccupIsNotMistakenForASlowPhone() {
        val b = Backlog()
        assertFalse((1..45).any { b.hopeless(it, 1000.0 + it) })
        assertFalse((45 downTo 0).any { b.hopeless(it, 1050.0 + (45 - it) * 6) })
        assertTrue("a slow phone skips ahead", (0..60).any { b.hopeless(12, 2000.0 + it * 16) })
        assertTrue("and never drags a long queue along", Backlog().hopeless(61, 0.0))
    }

    @Test fun nonsensePacketsAreHarmless() {
        val v = VideoReceiver { }
        val r = java.util.Random(1)
        for (i in 0 until 3000) v.onPacket(3 + r.nextInt(2), r.nextInt(5000).toLong(), ByteArray(r.nextInt(60)).also(r::nextBytes), i.toDouble())
        assertNotNull(v.report(1e6))
    }

    @Test fun unevenArrivalIsShownEvenly() {
        val clock = PlayoutClock()
        val r = java.util.Random(3)
        fun run(jitterMs: Int): Pair<Double, Double> {
            val gaps = ArrayList<Double>(); val waits = ArrayList<Double>(); var last = 0L
            for (i in 0 until 900) {
                val now = 5_000_000_000 + i * 16_667_000L + (r.nextDouble() * jitterMs * 1e6).toLong()
                val due = clock.due(i * 16_667L, now)
                if (i > 500) { gaps += (due - last) / 1e6; waits += (due - now) / 1e6 }
                last = due
            }
            return gaps.maxOf { abs(it - 16.667) } to waits.average()
        }
        val (uneven, _) = run(12)
        assertTrue("off by $uneven ms", uneven < 4)
        val (_, wait) = run(0)
        assertTrue("calm Wi-Fi costs no time: $wait ms", wait < 0.7)
    }

    // Clips

    @Test fun clipsArriveWholeEvenAcrossALostConnection() {
        val file = java.io.ByteArrayOutputStream()
        val events = java.util.Collections.synchronizedList(ArrayList<String>())
        val target = object : ClipTarget {
            override fun create(news: ClipNews) = if (news.size > 1000) null else object : ClipTarget.Sink {
                override fun write(data: java.nio.ByteBuffer) { while (data.hasRemaining()) file.write(data.get().toInt()) }
                override fun keep(): android.net.Uri? { events += "kept"; return null }
                override fun discard() { events += "thrown away" }
            }
        }
        val c = ClipCollector(target, { id, have -> events += "fetch $id $have" }, { events += "got $it" }, { }, { _, _ -> events += "saved" })
        val news = ClipNews(7, "ready", false, 300, 5.0)
        val whole = ByteArray(300) { it.toByte() }
        fun piece(from: Int, n: Int) = c.chunk(7, from.toLong(), java.nio.ByteBuffer.wrap(whole, from, n).slice())
        c.offered(news)
        piece(0, 100); piece(100, 50)
        c.offered(news) // the connection was lost and is back
        piece(100, 50); piece(250, 50) // leftovers: out of turn, ignored
        piece(150, 150)
        c.offered(news) // the PC had not heard yet
        c.offered(ClipNews(8, "ready", false, 5000, 5.0)) // no room for this one
        c.close(); Thread.sleep(200)
        assertArrayEquals(whole, file.toByteArray())
        assertEquals(listOf("fetch 7 0", "fetch 7 150", "kept", "fetch 7 300", "got 7", "saved", "got 7", "saved"), events.toList())
    }

    @Test fun looksAreTheOnesOfThePc() {
        assertEquals(listOf("Original", "Vivid", "Vivid Warm", "Vivid Cool", "Dramatic", "Dramatic Warm", "Dramatic Cool", "Mono", "Silvertone", "Noir"), PhotoLook.entries.map { it.title })
        assertArrayEquals(doubleArrayOf(1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0), PhotoLook.ORIGINAL.matrix(), 1e-9)
        assertArrayEquals(doubleArrayOf(1.5287, -0.3, -0.0303, -0.0535), PhotoLook.VIVID_WARM.matrix().copyOf(4), 1e-4)
        assertEquals(-0.0535f * 255, PhotoLook.VIVID_WARM.forAndroid()[4], 0.02f)
        for (grey in listOf(PhotoLook.MONO, PhotoLook.SILVERTONE, PhotoLook.NOIR)) grey.matrix().let { m -> for (c in 0..3) { assertEquals(m[c], m[4 + c], 1e-9); assertEquals(m[c], m[8 + c], 1e-9) } }
    }

    @Test fun phonesAreSortedByWhatTheyCanDo() {
        assertEquals(Tier.LOW, DeviceCheck(2.0, 8)); assertEquals(Tier.LOW, DeviceCheck(12.0, 8, hardware = false))
        assertEquals(Tier.MID, DeviceCheck(4.0, 8)); assertEquals(Tier.HIGH, DeviceCheck(8.0, 8)); assertEquals(Tier.HIGH, DeviceCheck(5.6, 8, rated = 33))
        assertEquals("never more than the decoder can do", Quality.BALANCED, Device(true, true, true, Tier.HIGH, Quality.BALANCED).fitting)
        assertEquals("ultra is only ever chosen by hand", Quality.SHARP, Device(true, true, true, Tier.HIGH, Quality.ULTRA).fitting)
    }
    private fun DeviceCheck(gb: Double, cores: Int, hardware: Boolean = true, rated: Int = 0) = Device.tierOf(gb, cores, false, hardware, rated)

    // Tilt

    @Test fun leaningThePhoneLeansTheCamera() {
        fun lean(degrees: Double, back: Double = 0.0, m: MotionEngine = MotionEngine()): Float {
            val a = Math.toRadians(degrees); val b = Math.toRadians(back)
            m.onGravity((-sin(a) * cos(b) * 9.81).toFloat(), (cos(a) * cos(b) * 9.81).toFloat(), (sin(b) * 9.81).toFloat())
            return m.settle(1.0).pose.angle
        }
        assertEquals("a slightly crooked hand is as good as level", 0f, lean(1.5), 0.4f)
        assertEquals("clockwise is positive", 20f, lean(20.0), 0.1f)
        assertEquals(-20f, lean(-20.0), 0.1f)
        assertEquals("tipping it back changes nothing", 20f, lean(20.0, 30.0), 0.1f)
        for (far in listOf(60, 90)) for (side in listOf(1, -1)) assertEquals("all the way round", 1f, kotlin.math.cos(Math.toRadians(lean(side * far.toDouble()).toDouble() - side * far)).toFloat(), 1e-4f)
        assertEquals(0f, lean(30.0, 80.0), 0.1f) // straight up there is no sideways
        assertEquals(0f, MotionEngine().apply { followRoll = false }.let { lean(25.0, 0.0, it) }, 0.01f)
    }

    @Test fun rolledOverItStillLooksDownAndUpAndKeepsItsTilt() {
        for (roll in listOf(-90.0, 60.0, 135.0)) {
            val m = engine().apply { gyroGain = 1f }; val a = Math.toRadians(roll)
            fun rest(back: Double, rate: Double = 0.0) { val b = Math.toRadians(back); clock += 5_000_000
                // Tipped about a level axis, which for a rolled phone is not its own.
                m.onGyro((rate * cos(a)).toFloat(), (rate * sin(a)).toFloat(), 0f, (-sin(a) * cos(b) * 9.81).toFloat(), (cos(a) * cos(b) * 9.81).toFloat(), (sin(b) * 9.81).toFloat(), clock) }
            for (i in 0..200) { val x = a * i / 200; clock += 5_000_000; m.onGyro(0f, 0f, (-a).toFloat(), (-sin(x) * 9.81).toFloat(), (cos(x) * 9.81).toFloat(), 0f, clock) }
            m.reset(); repeat(200) { rest(0.0) }
            fun tip(from: Double, to: Double) { val n = (abs(to - from) / 0.6).toInt(); for (i in 1..n) rest(from + (to - from) * i / n, (if (to < from) 1 else -1) * Math.toRadians(120.0)) }
            m.settle(3.0).let { assertEquals("rolled $roll", roll.toFloat(), it.pose.angle, 1f); assertEquals(0f, it.pitch + start, 1f) }
            tip(0.0, 80.0); m.settle(1.0).let { assertEquals("looks down, rolled $roll", bent(-80.0), it.pitch + start, 3f); assertEquals(0f, it.yaw, 3f) }
            tip(80.0, 0.0); m.settle(1.0).let { assertEquals("and back, rolled $roll", 0f, it.pitch + start, 2f); assertEquals("still tilted", roll.toFloat(), it.pose.angle, 3f); assertEquals(0f, it.yaw, 3f) }
        }
    }

    /** Rolled over the side once and back again, in one go, leaned back by [back] degrees all the while. */
    @Test fun aWholeTurnNeverSpinsBack() {
        for (back in listOf(0.0, 20.0)) {
            val m = MotionEngine(); var last = 0f; val b = Math.toRadians(back)
            fun to(degrees: Int) { val a = Math.toRadians(degrees.toDouble()); repeat(4) {
                m.onGravity((-sin(a) * cos(b) * 9.81).toFloat(), (cos(a) * cos(b) * 9.81).toFloat(), (sin(b) * 9.81).toFloat())
                val now = m.step(1 / 120.0, 0f).pose.angle; assertTrue("$last to $now at $degrees, leaned back $back", abs(now - last) < 3f); last = now } }
            for (d in 0..360) to(d)
            assertEquals(360f, m.settle(1.0).pose.angle, 3f); last = m.settle(0.01).pose.angle
            for (d in 360 downTo 0) to(d)
            assertEquals(0f, m.settle(1.0).pose.angle, 1f)
        }
    }

    @Test fun aGameThatTiltsItselfGetsTheAngleAndThePictureStays() {
        val m = MotionEngine().apply { leansItself = true; shake = Shake.WALK }
        val a = Math.toRadians(70.0); m.onGravity((-9.81 * sin(a)).toFloat(), (9.81 * cos(a)).toFloat(), 0f)
        val path = List(600) { m.step(1 / 120.0, 1f) }.drop(240)
        assertTrue("the game is told one calm angle", path.all { abs(it.roll - 70f) < 0.2f })
        assertTrue("and only the steps rock the picture", path.all { abs(it.pose.angle) < 5f } && path.maxOf { abs(it.pose.angle) } > 1f)
        m.leansItself = false
        assertEquals("otherwise the picture leans", 70f, List(600) { m.step(1 / 120.0, 0f) }.drop(300).map { it.pose.angle }.average().toFloat(), 1.5f)
        m.shake = Shake.OFF
        assertEquals("with the same enlargement at every angle", 1.2, m.settle(4.0).pose.enlarge(9.0, 16.0, 28.4, 16.0), 0.001)
    }

    @Test fun centerIsStraightAndLevelAtOnce() {
        val m = MotionEngine()
        fun leaned(d: Double) = m.onGravity((-9.81 * sin(Math.toRadians(d))).toFloat(), (9.81 * cos(Math.toRadians(d))).toFloat(), 0f)
        leaned(24.0); m.drag(370f, 30f); m.release(0f, 0f); m.settle(6.0)
        m.center()
        val path = List(60) { m.step(1 / 120.0, 0f) }
        assertEquals("level, though the phone still leans", 0f, path.last().pose.angle, 0.3f)
        assertEquals("the short way round", 360f, path.last().yaw, 0.1f); assertEquals(0f, path.last().pitch - 10f, 0.3f)
        assertTrue("without a jump", path.zipWithNext { a, b -> maxOf(abs(a.yaw - b.yaw), abs(a.pitch - b.pitch), abs(a.pose.angle - b.pose.angle)) }.max() < 4f)
        leaned(44.0); assertTrue("from there it tilts again", m.settle(1.0).pose.angle > 15f)
        leaned(0.0); m.settle(1.0); leaned(24.0)
        assertEquals("once the phone was upright, all is as before", 24f, m.settle(1.0).pose.angle, 0.1f)
    }

    @Test fun rockingTheHandDoesNotPumpThePicture() {
        val m = MotionEngine().apply { shown = 9f / 16; filmed = 9f / 16 * 1.35f }
        val zoom = List(1200) { i ->
            val a = Math.toRadians(12 * sin(i / 120.0 * 2 * PI * 0.5))
            m.onGravity((-9.81 * sin(a)).toFloat(), (9.81 * cos(a)).toFloat(), 0f)
            m.step(1 / 120.0, 0f).pose.enlarge(9.0 / 16, 1.0, 9.0 / 16 * 1.35, 1.0)
        }.drop(240)
        assertTrue("between ${zoom.min()} and ${zoom.max()}", zoom.max() - zoom.min() < 0.04)
        m.onGravity(0f, 9.81f, 0f)
        m.settle(12.0).pose.let { assertEquals("level for a while, it goes back", 0f, abs(it.angle) + it.room, 0.002f) }
    }

    @Test fun aFingerFindsThePointItTouches() {
        for (filmed in listOf(0.76f, 0.5625f, 0.4f)) for (p in listOf(Pose(), Pose(20f, 0.01f, -0.02f, 0.02f), Pose(-170f, 0f, 0f, 0.05f)))
            for ((x, y) in listOf(0.5f to 0.5f, 0.2f to 0.7f, 0.9f to 0.1f)) {
                val (sx, sy) = p.onScreen(x, y, 0.5625f, filmed); val (bx, by) = p.inPicture(sx, sy, 0.5625f, filmed)
                assertEquals(x, bx, 1e-4f); assertEquals(y, by, 1e-4f)
            }
        val (x, y) = Pose(90f).onScreen(0.5f, 0f, 1f, 1f)
        assertEquals("a camera leaned to the right sees the top on the left", -0.5f, x, 1e-4f); assertEquals(0f, y, 1e-4f)
    }

    @Test fun aLeaningPictureAlwaysFillsItsFrame() {
        for (angle in -180..180 step 5) for (allW in listOf(9.0, 12.15, 16.0)) {
            val p = Pose(angle.toFloat(), 0.03f, -0.03f, 0.03f); val e = p.enlarge(9.0, 16.0, allW, 16.0)
            val a = Math.toRadians(angle.toDouble())
            for (x in listOf(-4.5, 4.5)) for (y in listOf(-8.0, 8.0)) {
                assertTrue(abs((x * cos(a) - y * sin(a)) / e + 0.48) <= allW / 2 + 1e-6)
                assertTrue(abs((x * sin(a) + y * cos(a)) / e - 0.48) <= 8 + 1e-6)
            }
        }
        assertEquals("level needs none", 1.0, Pose().enlarge(9.0, 16.0, 12.15, 16.0), 1e-9)
    }

}
