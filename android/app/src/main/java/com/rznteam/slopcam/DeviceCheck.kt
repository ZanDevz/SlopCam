package com.rznteam.slopcam

import android.app.ActivityManager
import android.content.Context
import android.hardware.Sensor
import android.hardware.SensorManager
import android.hardware.camera2.CameraAccessException
import android.hardware.camera2.CameraCharacteristics
import android.hardware.camera2.CameraManager
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build

enum class Tier { LOW, MID, HIGH }
enum class Quality(val short: Int, val fps: Int, val mbps: Int) { SAVER(540, 30, 8), BALANCED(720, 60, 16), SHARP(1080, 60, 30),
    /** As sharp as the PC draws it. Never chosen by itself. */
    ULTRA(1440, 60, 50) }

/** What this phone can do. Anything it cannot is said out loud instead of silently not working. */
/** [depth]: a camera that measures distances (ToF). ARCore uses it by itself where there is one, and does without it elsewhere. */
data class Device(val gyro: Boolean, val tilt: Boolean, val decoder: Boolean, val tier: Tier, val best: Quality, val depth: Boolean = false) {
    /** What "automatic" means here. */
    val fitting get() = when (tier) { Tier.LOW -> Quality.SAVER; Tier.MID -> Quality.BALANCED; Tier.HIGH -> Quality.SHARP }.coerceAtMost(best)

    companion object {
        fun inspect(context: Context): Device {
            val sensors = context.getSystemService(SensorManager::class.java)
            val memory = context.getSystemService(ActivityManager::class.java)
            val gigabytes = ActivityManager.MemoryInfo().also(memory::getMemoryInfo).totalMem / 1e9
            val decoders = try { MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.filter { !it.isEncoder && MediaFormat.MIMETYPE_VIDEO_AVC in it.supportedTypes } } catch (_: RuntimeException) { emptyList() }
            val hardware = decoders.any { it.isHardwareAccelerated }
            fun copes(q: Quality) = decoders.any { it.copes(q) }
            val best = Quality.entries.lastOrNull(::copes) ?: Quality.SAVER
            val rated = if (Build.VERSION.SDK_INT >= 31) Build.VERSION.MEDIA_PERFORMANCE_CLASS else 0
            return Device(
                gyro = sensors.getDefaultSensor(Sensor.TYPE_GYROSCOPE) != null,
                tilt = sensors.getDefaultSensor(Sensor.TYPE_GRAVITY) != null || sensors.getDefaultSensor(Sensor.TYPE_ACCELEROMETER) != null,
                decoder = decoders.isNotEmpty(), tier = tierOf(gigabytes, Runtime.getRuntime().availableProcessors(), memory.isLowRamDevice, hardware, rated), best = best,
                depth = measuresDistances(context),
            )
        }

        private fun measuresDistances(context: Context) = try {
            val cameras = context.getSystemService(CameraManager::class.java)
            cameras.cameraIdList.map(cameras::getCameraCharacteristics).any {
                it[CameraCharacteristics.LENS_FACING] == CameraCharacteristics.LENS_FACING_BACK &&
                    it[CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES]?.contains(CameraCharacteristics.REQUEST_AVAILABLE_CAPABILITIES_DEPTH_OUTPUT) == true
            }
        } catch (_: CameraAccessException) { false } catch (_: RuntimeException) { false }

        fun tierOf(gigabytes: Double, cores: Int, lowRam: Boolean, hardwareDecoder: Boolean, performanceClass: Int) = when {
            performanceClass >= 31 -> Tier.HIGH
            lowRam || !hardwareDecoder || gigabytes < 3.3 || cores < 6 -> Tier.LOW
            gigabytes >= 7 && cores >= 8 -> Tier.HIGH
            else -> Tier.MID
        }

        private fun MediaCodecInfo.copes(q: Quality): Boolean {
            val video = getCapabilitiesForType(MediaFormat.MIMETYPE_VIDEO_AVC)?.videoCapabilities ?: return false
            val long = q.short * 16 / 9 / 2 * 2
            return try { video.areSizeAndRateSupported(long, q.short, q.fps.toDouble()) || video.areSizeAndRateSupported(q.short, long, q.fps.toDouble()) } catch (_: IllegalArgumentException) { false }
        }
    }
}
