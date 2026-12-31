package com.rznteam.slopcam

import android.Manifest
import android.content.pm.PackageManager
import android.util.Size
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts.RequestPermission
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.ReaderException
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import java.util.concurrent.Executors

/** The first screen: point the phone at the QR code in the PC window. */
@Composable
fun PairingScreen(onPaired: (Pairing) -> Unit) {
    val context = LocalContext.current
    var allowed by remember { mutableStateOf(ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) }
    val ask = rememberLauncherForActivityResult(RequestPermission()) { allowed = it }
    LaunchedEffect(Unit) { if (!allowed) ask.launch(Manifest.permission.CAMERA) }
    var wrongCode by remember { mutableStateOf(false) }

    PairingLayout(allowed, wrongCode, { ask.launch(Manifest.permission.CAMERA) }) {
        QrCamera { text -> val p = Pairing.parse(text); if (p != null) onPaired(p) else wrongCode = true }
    }
}

@Composable
fun PairingLayout(allowed: Boolean, wrongCode: Boolean, onAllow: () -> Unit, camera: @Composable () -> Unit) {
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        if (allowed) { camera(); ScanFrame() }
        Column(Modifier.fillMaxSize().safeDrawingPadding().padding(28.dp), Arrangement.SpaceBetween, Alignment.CenterHorizontally) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Label(stringResource(R.string.app_name), size = 28.sp, weight = FontWeight.SemiBold)
                Label(stringResource(R.string.pair_title), Modifier.padding(top = 6.dp).widthIn(max = 320.dp), size = 16.sp, align = TextAlign.Center)
            }
            Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                if (!allowed) {
                    Label(stringResource(R.string.pair_permission), Modifier.widthIn(max = 320.dp).padding(bottom = 16.dp), Look.Quiet, 15.sp, align = TextAlign.Center)
                    Label(stringResource(R.string.pair_allow), Modifier.clip(CircleShape).background(Look.Amber).clickable(role = Role.Button, onClick = onAllow)
                        .padding(horizontal = 26.dp, vertical = 14.dp), Color.Black, 16.sp, FontWeight.SemiBold)
                } else {
                    Label(stringResource(if (wrongCode) R.string.pair_wrong else R.string.pair_hint), Modifier.widthIn(max = 320.dp),
                        if (wrongCode) Look.Amber else Color.White, 15.sp, align = TextAlign.Center)
                }
            }
        }
    }
}

@Composable
private fun ScanFrame() = Canvas(Modifier.fillMaxSize().graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }) {
    val side = minOf(size.width, size.height) * 0.62f
    val box = Rect(Offset((size.width - side) / 2, (size.height - side) / 2), androidx.compose.ui.geometry.Size(side, side))
    val hole = Path().apply { addRoundRect(RoundRect(box, CornerRadius(28.dp.toPx()))) }
    drawRect(Color.Black.copy(alpha = 0.55f))
    drawPath(hole, Color.Black, blendMode = BlendMode.Clear)
    drawPath(hole, Look.Amber, style = Stroke(3.dp.toPx()))
}

@Composable
private fun QrCamera(onCode: (String) -> Unit) {
    val owner = LocalLifecycleOwner.current
    val found by rememberUpdatedState(onCode)
    val worker = remember { Executors.newSingleThreadExecutor() }
    var provider by remember { mutableStateOf<ProcessCameraProvider?>(null) }
    DisposableEffect(Unit) { onDispose { provider?.unbindAll(); worker.shutdown() } }
    AndroidView({ context ->
        PreviewView(context).also { view ->
            val main = ContextCompat.getMainExecutor(context)
            val future = ProcessCameraProvider.getInstance(context)
            future.addListener({
                val preview = Preview.Builder().build().also { it.surfaceProvider = view.surfaceProvider }
                val analysis = ImageAnalysis.Builder()
                    .setResolutionSelector(ResolutionSelector.Builder().setResolutionStrategy(
                        ResolutionStrategy(Size(1280, 720), ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER)).build())
                    .build()
                val reader = QRCodeReader()
                analysis.setAnalyzer(worker) { image -> image.use { readQr(reader, it) }?.let { text -> main.execute { found(text) } } }
                try {
                    provider = future.get().also {
                        it.unbindAll()
                        it.bindToLifecycle(owner, CameraSelector.DEFAULT_BACK_CAMERA, preview, analysis)
                    }
                } catch (_: IllegalArgumentException) { } // no back camera
            }, main)
        }
    }, Modifier.fillMaxSize())
}

private fun readQr(reader: QRCodeReader, image: ImageProxy): String? {
    val plane = image.planes[0]
    val luma = ByteArray(plane.buffer.remaining()).also(plane.buffer::get)
    val source = PlanarYUVLuminanceSource(luma, plane.rowStride, luma.size / plane.rowStride, 0, 0,
        image.width, minOf(image.height, luma.size / plane.rowStride), false)
    return try {
        reader.decode(BinaryBitmap(HybridBinarizer(source)), mapOf(DecodeHintType.TRY_HARDER to true, DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE))).text
    } catch (_: ReaderException) { null } finally { reader.reset() }
}
