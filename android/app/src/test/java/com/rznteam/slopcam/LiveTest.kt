package com.rznteam.slopcam

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.io.File
import java.util.Collections
import kotlin.math.PI

/** The app's own networking and motion code against a real PC server: TestBench --serve PORT KEY SECONDS FILE. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class LiveTest {
    @Test fun filmsAndSteersARealPc() {
        val target = System.getProperty("slopcam.pc")
        assumeTrue("no PC given", target != null && System.getProperty("slopcam.film") == null)
        val (port, hex) = target!!.split(':')
        val key = hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray()

        val links = Collections.synchronizedList(ArrayList<Link>())
        val frames = Collections.synchronizedList(ArrayList<VideoFrame>())
        var status = ""
        var ping = -1
        var rolled = 0f
        val motion = MotionEngine().apply { stabilizer = 0f; gyroOn = true }
        var forward = 0f
        val news = Collections.synchronizedList(ArrayList<String>())
        val folder = System.getProperty("slopcam.out")?.let(::File)?.parentFile ?: File(System.getProperty("java.io.tmpdir"))
        lateinit var client: CamClient
        val clips = ClipCollector(object : ClipTarget {
            override fun create(news: ClipNews): ClipTarget.Sink = File(folder, if (news.photo) "live.jpg" else "live.mp4").outputStream().channel.let { c -> object : ClipTarget.Sink {
                override fun write(data: java.nio.ByteBuffer) { while (data.hasRemaining()) c.write(data) }
                override fun keep(): android.net.Uri? { c.close(); return null }
                override fun discard() = c.close()
            } }
        }, { id, have -> client.fetch(id, have) }, { client.got(it) }, { }, { _, photo -> news += if (photo) "photo saved" else "video saved" })
        client = CamClient(Pairing(listOf("127.0.0.1"), port.toInt(), key, "PC", ""), null, { """{"name":"Test","system":"Android 15"}""".toByteArray() }, object : CamClient.Listener {
            override fun onClip(json: String) { news += json; println("CLIP ${System.currentTimeMillis() % 100000} $json"); ClipNews.parse(json)?.let { if (it.stage == "ready") clips.offered(it) } }
            override fun onChunk(id: Long, offset: Long, data: java.nio.ByteBuffer) = clips.chunk(id, offset, data)
            override fun onLink(link: Link) { links += link }
            override fun onVideoFrame(frame: VideoFrame) { frames += frame }
            override fun onStatus(json: String) { status = json; println("STATUS ${System.currentTimeMillis() % 100000} $json") }
            override fun onPing(millis: Int) { ping = millis }
        }, { """{"shape":"vertical","short":406,"fps":60,"mbps":10,"clipShort":1080,"clipFps":60,"clipQuality":1}""".toByteArray() }) { dt ->
            val o = motion.step(dt, forward); rolled = o.roll
            ControlState(1, (if (o.aiming) ControlState.AIM else 0) or ControlState.HOLD_RIGHT, o.yaw, o.pitch, 0f, forward, 0f, o.zoom, o.pose.copy(angle = o.roll))
        }
        client.start()
        val limit = System.nanoTime() + 45_000_000_000 // the scan tries one key after another
        while (frames.isEmpty() && System.nanoTime() < limit) Thread.sleep(20)
        assertTrue("connected: $links", Link.CONNECTED in links)
        val first = frames.first()
        assertTrue("filmed ${first.width} x ${first.height}: upright and with room to lean", first.height in 600..1000 && first.width in 406..first.height)
        client.freecam(CamClient.FREECAM_ENTER)
        while ("\"freecam\":\"on\"" !in status && System.nanoTime() < limit) Thread.sleep(20)
        assertTrue("freecam on: $status", "\"freecam\":\"on\"" in status)
        Thread.sleep(1500) // the film starts anew with less room around it, and the camera finds the horizon
        assertTrue("a stream starts with a key frame", frames.first().isKey)

        // Swing the phone 90 degrees to the right in one second, at a sensor rate of 400 Hz.
        val from = frames.size; val began = System.nanoTime()
        for (i in 0..400) {
            motion.onGyro(0f, (-PI / 2).toFloat(), 0f, 0f, 9.81f, 0f, 1_000_000_000L + i * 2_500_000L)
            while (System.nanoTime() < began + i * 2_500_000L) Thread.onSpinWait()
        }
        motion.zoomTo(2f); forward = 1f
        Thread.sleep(1500)
        forward = 0f
        val seconds = (System.nanoTime() - began) / 1e9
        val rate = (frames.size - from) / seconds
        val lean = 25 * PI / 180 // the phone leans, and stays that way
        repeat(200) { motion.onGravity((-9.81 * kotlin.math.sin(lean)).toFloat(), (9.81 * kotlin.math.cos(lean)).toFloat(), 0f); Thread.sleep(10) }
        client.photo(PhotoLook.VIVID_WARM)
        val savedBy = System.nanoTime() + 8_000_000_000
        while (!news.contains("photo saved") && System.nanoTime() < savedBy) Thread.sleep(20)
        assertTrue("it arrived: $news", news.contains("photo saved"))
        client.close()
        System.getProperty("slopcam.out")?.let { out -> File(out).outputStream().use { f -> frames.forEach { f.write(it.data) } } }
        println("LIVE rolled $rolled, ${"%.1f".format(rate)} fps, ping $ping ms, ${first.width}x${first.height}, status $status")
        assertTrue("frame rate was $rate", rate > 45)
        assertTrue("game in focus: $status", status.contains("\"focused\":true"))
        assertTrue(frames.zipWithNext().all { (a, b) -> b.ptsUs > a.ptsUs })
    }

    /**
     * Films a real game with its freecam on: calibrates, pans, zooms and walks. Writes where the phone pointed to
     * the file given with -Pslopcam.film, so that it can be compared with where the game's camera went.
     */
    @Test fun filmsARealGame() {
        val target = System.getProperty("slopcam.pc")
        val report = System.getProperty("slopcam.film")
        assumeTrue("no game given", target != null && report != null)
        val (port, hex) = target!!.split(':')
        val frames = Collections.synchronizedList(ArrayList<Pair<Long, VideoFrame>>())
        val said = Collections.synchronizedList(ArrayList<String>())
        val path = Collections.synchronizedList(ArrayList<String>())
        val motion = MotionEngine().apply { gyroOn = true; gyroGain = 1f; stabilizer = 0f }
        var forward = 0f
        var part = "start"
        val client = CamClient(Pairing(listOf("127.0.0.1"), port.toInt(), hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray(), "PC", ""), null, { ByteArray(2) }, object : CamClient.Listener {
            override fun onLink(link: Link) = Unit
            override fun onVideoFrame(frame: VideoFrame) { frames += System.currentTimeMillis() to frame }
            override fun onStatus(json: String) { if (said.lastOrNull() != json) said += json }
            override fun onPing(millis: Int) = Unit
        }, { """{"shape":"vertical","short":1080,"fps":60,"mbps":20,"clipShort":1080,"clipFps":60,"clipQuality":1}""".toByteArray() }) { dt ->
            val o = motion.step(dt, forward)
            path += "${System.currentTimeMillis()} $part ${o.yaw} ${o.pitch} ${o.zoom} ${o.pose.angle}"
            ControlState(1, (if (o.aiming) ControlState.AIM else 0) or ControlState.HOLD_RIGHT, o.yaw, o.pitch, 0f, forward, 0f, o.zoom, o.pose.copy(angle = o.roll))
        }
        client.start()
        val limit = System.nanoTime() + 45_000_000_000 // the scan tries one key after another
        while (frames.isEmpty() && System.nanoTime() < limit) Thread.sleep(20)
        Thread.sleep(500)
        client.freecam(CamClient.FREECAM_ENTER)
        while ("\"freecam\":\"on\"" !in said.last() && System.nanoTime() < limit) Thread.sleep(50)
        part = "calibrate"; client.calibrate()
        Thread.sleep(1000)
        while (said.last().contains("\"running\"") && System.nanoTime() < limit + 10_000_000_000) Thread.sleep(50)
        Thread.sleep(600)
        fun hand(name: String, seconds: Double, yawRate: (Double) -> Double, pitchRate: (Double) -> Double) {
            part = name
            val began = System.nanoTime()
            for (i in 0..(seconds * 200).toInt()) {
                val t = i / 200.0
                motion.onGyro(Math.toRadians(pitchRate(t)).toFloat(), Math.toRadians(-yawRate(t)).toFloat(), 0f, 0f, 9.81f, 0f, began + i * 5_000_000L)
                while (System.nanoTime() < began + i * 5_000_000L) Thread.sleep(1)
            }
        }
        hand("swing", 4.0, { t -> 30 * PI * kotlin.math.cos(PI * t) }, { t -> 10 * PI * kotlin.math.cos(PI * t) }) // 30 and 10 degrees each way, every 2 s
        hand("turn", 1.0, { 90.0 }, { 0.0 })
        part = "rest"; Thread.sleep(1200)
        part = "zoom"; motion.zoomTo(2f); Thread.sleep(1200)
        part = "wide"; motion.zoomTo(0.5f); Thread.sleep(1500)
        motion.zoomTo(1f); Thread.sleep(700)
        fun lean(name: String, degrees: Double, millis: Long) {
            part = name
            val a = Math.toRadians(degrees)
            motion.onGravity((-9.81 * kotlin.math.sin(a)).toFloat(), (9.81 * kotlin.math.cos(a)).toFloat(), 0f)
            Thread.sleep(millis)
        }
        lean("lean20", 23.0, 1800); lean("level", 0.0, 1800)
        motion.zoomTo(2f); lean("settle", 0.0, 900)
        lean("lean-30", -33.0, 2200); lean("level2", 0.0, 1800)
        motion.zoomTo(1f); lean("settle2", 0.0, 900)
        part = "walk"; motion.shake = Shake.WALK; forward = 1f; Thread.sleep(2000)
        part = "car"; motion.shake = Shake.CAR; forward = 0f; Thread.sleep(2000)
        part = "end"; motion.shake = Shake.OFF; client.freecam(CamClient.FREECAM_LEAVE); Thread.sleep(1500)
        client.close()
        File(report!!).writeText(path.joinToString("\n"))
        File("$report.h264").outputStream().use { f -> frames.forEach { f.write(it.second.data) } }
        File("$report.txt").writeText("${frames.last().second.width}x${frames.last().second.height}\n" + said.joinToString("\n") + "\n" + frames.joinToString(" ") { it.first.toString() })
        assertTrue("game in focus: ${said.last()}", said.last().contains("\"focused\":true"))
        assertTrue("calibrated: ${said.last()}", said.last().contains("\"calibration\":\"done\""))
    }

    @Test fun oldCodeIsRefused() {
        val target = System.getProperty("slopcam.pc")
        assumeTrue("no PC given", target != null && System.getProperty("slopcam.film") == null)
        val links = Collections.synchronizedList(ArrayList<Link>())
        val client = CamClient(Pairing(listOf("127.0.0.1"), target!!.substringBefore(':').toInt(), ByteArray(16), "PC", ""), null, { ByteArray(0) }, object : CamClient.Listener {
            override fun onLink(link: Link) { links += link }
            override fun onVideoFrame(frame: VideoFrame) = Unit
            override fun onStatus(json: String) = Unit
            override fun onPing(millis: Int) = Unit
        }, { ByteArray(0) }) { ControlState() }
        client.start()
        val limit = System.nanoTime() + 8_000_000_000
        while (Link.REFUSED !in links && System.nanoTime() < limit) Thread.sleep(20)
        client.close()
        assertEquals(listOf(Link.CONNECTING, Link.REFUSED), links.toList())
    }
}
