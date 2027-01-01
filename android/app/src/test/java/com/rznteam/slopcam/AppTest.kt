package com.rznteam.slopcam

import android.content.Intent
import android.content.pm.PackageManager
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.net.Uri
import android.view.KeyEvent
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasScrollAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createEmptyComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.test.core.app.ActivityScenario
import androidx.test.core.app.ApplicationProvider
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.shadows.MediaCodecInfoBuilder
import org.robolectric.shadows.ShadowMediaCodecList
import org.robolectric.util.ReflectionHelpers

/** Starts the whole app the way a phone does. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35], qualifiers = "in-w392dp-h852dp-420dpi")
class AppTest {
    @get:Rule val compose = createEmptyComposeRule()
    private val app = ApplicationProvider.getApplicationContext<android.app.Application>()
    private val prefs = app.getSharedPreferences("slopcam", 0)
    private val link = "slopcam://pair?v=1&h=127.0.0.1&p=9&k=AAECAwQFBgcICQoLDA0ODw&n=PC-UJI" // nothing listens on port 9

    /**
     * One long test on purpose. AndroidX keeps the first Application of a process in a static field, and all tests here
     * share one process, so a second test that opens MainActivity would see the saved pairing of the first.
     */
    @Test fun newPhonePairsFilmsAndForgetsThePc() {
        ActivityScenario.launch(MainActivity::class.java).use { compose.onNodeWithText("Device Not Supported").assertExists() } // no video decoder yet
        val avc = MediaCodecInfo.CodecCapabilities.createFromProfileLevel("video/avc", MediaCodecInfo.CodecProfileLevel.AVCProfileHigh, MediaCodecInfo.CodecProfileLevel.AVCLevel42)
        ShadowMediaCodecList.addCodec(MediaCodecInfoBuilder.newBuilder().setName("test.avc").setCapabilities(avc).build())
        for (list in listOf("sAllCodecInfos", "sRegularCodecInfos")) ReflectionHelpers.setStaticField(MediaCodecList::class.java, list, null) // Android reads the list once
        ActivityScenario.launch(MainActivity::class.java).use { scenario ->
            compose.onNodeWithText("Device Scan").assertExists() // first of all it says what this phone can do
            compose.onNodeWithText("Lanjut").performScrollTo().performClick()
            compose.onNodeWithText("Buka SlopCam di PC, lalu pindai kodenya").assertExists()
            compose.onNodeWithText("Izinkan kamera").assertExists()

            // The phone's own camera app read the code and opened it here.
            val code = Intent(Intent.ACTION_VIEW, Uri.parse(link))
            scenario.onActivity { InstrumentationRegistry.getInstrumentation().callActivityOnNewIntent(it, code) }
            assertEquals("a link alone pairs nothing", null, prefs.getString("pairing", null))
            compose.onNodeWithText("Hubungkan ke PC-UJI?").assertExists()
            compose.onNodeWithText("Hubungkan").performClick()
            assertEquals(link, prefs.getString("pairing", null))

            compose.onNodeWithText("PHOTO").assertExists() // the logo has opened onto the camera

            // Every button is safe while the PC can't be reached.
            compose.onNodeWithText("Center").performClick()
            compose.onNodeWithText("Nyalakan freecam dulu").assertExists()
            compose.onNodeWithText("PHOTO").performClick()
            compose.onNodeWithContentDescription("Take Photo").performClick()
            scenario.onActivity { it.onKeyDown(KeyEvent.KEYCODE_VOLUME_UP, KeyEvent(KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_VOLUME_UP)) }
            compose.onNodeWithContentDescription("Settings").performClick()
            compose.onNodeWithText("Test Turn 90°").assertExists()

            scenario.recreate() // Android restarting the screen keeps the PC
            compose.onNodeWithText("PHOTO").assertExists()

            compose.onNodeWithContentDescription("Settings").performClick()
            compose.onNode(hasText("Disconnect PC") and hasAnyAncestor(hasScrollAction())).performScrollTo().performClick()
            compose.onNodeWithText("Buka SlopCam di PC, lalu pindai kodenya").assertExists()
            assertFalse(prefs.contains("pairing"))
        }
    }

    @Test fun everyPermissionTheCodeNeedsIsDeclared() {
        val asked = app.packageManager.getPackageInfo(app.packageName, PackageManager.GET_PERMISSIONS).requestedPermissions!!.toSet()
        for (p in listOf("INTERNET", "CAMERA", "WAKE_LOCK", "HIGH_SAMPLING_RATE_SENSORS", "VIBRATE")) assertTrue(p, "android.permission.$p" in asked)
    }
}
