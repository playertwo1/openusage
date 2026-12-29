package com.openusage.companion.ui.settings

import android.content.Context
import android.util.Size
import androidx.activity.compose.BackHandler
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.google.common.util.concurrent.ListenableFuture
import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.ReaderException
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import com.openusage.ui.CompanionTokens
import java.nio.ByteBuffer
import java.util.concurrent.Executor
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

internal const val CAMERA_INIT_ERROR_MESSAGE =
    "Não foi possível iniciar a câmera neste aparelho. Feche o leitor e digite o código manualmente."

@Composable
fun QrScannerOverlay(
    errorMessage: String?,
    onQrDecoded: (String) -> Boolean,
    onClose: () -> Unit,
    modifier: Modifier = Modifier,
) {
    QrScannerOverlayContent(
        errorMessage = errorMessage,
        onQrDecoded = onQrDecoded,
        onClose = onClose,
        modifier = modifier,
    )
}

@Composable
internal fun QrScannerOverlayContent(
    errorMessage: String?,
    onQrDecoded: (String) -> Boolean,
    onClose: () -> Unit,
    modifier: Modifier = Modifier,
    cameraProviderFutureFactory: (Context) -> ListenableFuture<ProcessCameraProvider> = {
        ProcessCameraProvider.getInstance(it)
    },
    bindCamera: (
        providerFuture: ListenableFuture<ProcessCameraProvider>,
        lifecycleOwner: LifecycleOwner,
        previewView: PreviewView,
        analyzerExecutor: Executor,
        analyzer: ImageAnalysis.Analyzer,
    ) -> BoundCameraSession = ::bindDefaultBackCamera,
) {
    val context = LocalContext.current
    val lifecycleOwner = LocalLifecycleOwner.current
    val currentOnQrDecoded by rememberUpdatedState(onQrDecoded)
    val handled = remember { AtomicBoolean(false) }
    var cameraError by remember { mutableStateOf<String?>(null) }
    val previewView =
        remember {
            PreviewView(context).apply {
                implementationMode = PreviewView.ImplementationMode.COMPATIBLE
            }
        }

    BackHandler(onBack = onClose)

    DisposableEffect(lifecycleOwner) {
        cameraError = null
        val executor = Executors.newSingleThreadExecutor()
        val guard =
            QrScannerLifecycleGuard(
                handled = handled,
                shutdownExecutor = { executor.shutdown() },
            )
        val scratchBuffer = LuminanceScratchBuffer()
        val reader = QRCodeReader()
        val hints =
            mapOf(
                DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE),
                DecodeHintType.TRY_HARDER to true,
            )

        val providerFuture =
            runCatching {
                cameraProviderFutureFactory(context)
            }.onFailure {
                if (!guard.isDisposed) {
                    cameraError = CAMERA_INIT_ERROR_MESSAGE
                }
            }.getOrNull()

        providerFuture?.addListener(
            {
                runCatching {
                    guard.onProviderReady {
                        bindCamera(
                            providerFuture,
                            lifecycleOwner,
                            previewView,
                            executor,
                            ImageAnalysis.Analyzer { image ->
                                try {
                                    if (!guard.shouldAnalyzeFrame()) return@Analyzer
                                    val text =
                                        decodeQrFromImage(image, reader, hints, scratchBuffer)
                                            ?: return@Analyzer
                                    ContextCompat.getMainExecutor(context).execute {
                                        guard.dispatchDecodedQr(text, currentOnQrDecoded)
                                    }
                                } finally {
                                    image.close()
                                }
                            },
                        )
                    }
                }.onFailure {
                    if (!guard.isDisposed) {
                        cameraError = CAMERA_INIT_ERROR_MESSAGE
                    }
                }
            },
            ContextCompat.getMainExecutor(context),
        )

        onDispose {
            guard.dispose()
        }
    }

    Box(
        modifier =
            modifier
                .fillMaxSize()
                .background(Color.Black)
                .testTag("qr-scanner-overlay"),
    ) {
        AndroidView(
            factory = { previewView },
            modifier = Modifier.fillMaxSize(),
        )

        Box(
            modifier =
                Modifier
                    .align(Alignment.Center)
                    .size(230.dp)
                    .border(
                        BorderStroke(2.dp, CompanionTokens.ActionAccent),
                        RoundedCornerShape(20.dp),
                    ),
        )

        Column(
            modifier =
                Modifier
                    .align(Alignment.BottomCenter)
                    .fillMaxWidth()
                    .background(Color.Black.copy(alpha = 0.78f))
                    .safeDrawingPadding()
                    .padding(horizontal = 24.dp, vertical = 20.dp),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Text(
                text = "Aponte a câmera para o QR Code no OpenUsage Windows",
                style = MaterialTheme.typography.bodyMedium,
                color = CompanionTokens.TextPrimary,
                textAlign = TextAlign.Center,
            )
            val displayedError = errorMessage ?: cameraError
            if (displayedError != null) {
                Text(
                    text = displayedError,
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.WarningAccent,
                    textAlign = TextAlign.Center,
                    modifier = Modifier.testTag("qr-scanner-error"),
                )
            }
            Button(
                onClick = onClose,
                colors =
                    ButtonDefaults.buttonColors(
                        containerColor = CompanionTokens.SurfaceGrouped,
                        contentColor = CompanionTokens.TextPrimary,
                    ),
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                        .testTag("btn-close-qr-scanner"),
            ) {
                Text("Cancelar")
            }
        }
    }
}

private fun bindDefaultBackCamera(
    providerFuture: ListenableFuture<ProcessCameraProvider>,
    lifecycleOwner: LifecycleOwner,
    previewView: PreviewView,
    analyzerExecutor: Executor,
    analyzer: ImageAnalysis.Analyzer,
): BoundCameraSession {
    val provider = providerFuture.get()
    val preview =
        Preview.Builder().build().also {
            it.surfaceProvider = previewView.surfaceProvider
        }
    val resolution =
        ResolutionSelector
            .Builder()
            .setResolutionStrategy(
                ResolutionStrategy(
                    Size(1280, 720),
                    ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER,
                ),
            ).build()
    val analysis =
        ImageAnalysis
            .Builder()
            .setResolutionSelector(resolution)
            .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
            .build()
    analysis.setAnalyzer(analyzerExecutor, analyzer)
    try {
        provider.unbindAll()
        provider.bindToLifecycle(
            lifecycleOwner,
            CameraSelector.DEFAULT_BACK_CAMERA,
            preview,
            analysis,
        )
    } catch (e: Throwable) {
        runCatching { analysis.clearAnalyzer() }
        throw e
    }
    return BoundCameraSession(
        clearAnalyzer = { analysis.clearAnalyzer() },
        unbindAll = { provider.unbindAll() },
    )
}

internal data class BoundCameraSession(
    val clearAnalyzer: () -> Unit,
    val unbindAll: () -> Unit,
)

internal class QrScannerLifecycleGuard(
    private val handled: AtomicBoolean = AtomicBoolean(false),
    private val shutdownExecutor: () -> Unit,
) {
    private val disposed = AtomicBoolean(false)
    private var clearAnalyzerAction: (() -> Unit)? = null
    private var unbindAllAction: (() -> Unit)? = null

    val isDisposed: Boolean
        get() = disposed.get()

    fun shouldAnalyzeFrame(): Boolean = !disposed.get() && !handled.get()

    fun onProviderReady(bind: () -> BoundCameraSession): Boolean {
        if (disposed.get()) return false
        val session = bind()
        if (disposed.get()) {
            runCatching { session.clearAnalyzer() }
            runCatching { session.unbindAll() }
            return false
        }
        clearAnalyzerAction = session.clearAnalyzer
        unbindAllAction = session.unbindAll
        return true
    }

    fun dispatchDecodedQr(
        text: String,
        onQrDecoded: (String) -> Boolean,
    ): Boolean {
        if (disposed.get() || handled.get()) return false
        if (onQrDecoded(text)) {
            handled.set(true)
            return true
        }
        return false
    }

    fun dispose() {
        if (!disposed.compareAndSet(false, true)) return
        val clear = clearAnalyzerAction
        val unbind = unbindAllAction
        clearAnalyzerAction = null
        unbindAllAction = null
        runCatching { clear?.invoke() }
        runCatching { unbind?.invoke() }
        shutdownExecutor()
    }
}

internal class LuminanceScratchBuffer {
    private var bytes: ByteArray = ByteArray(0)

    fun copyFrom(
        buffer: ByteBuffer,
        width: Int,
        height: Int,
        rowStride: Int,
    ): ByteArray {
        if (width <= 0 || height <= 0 || rowStride <= 0) return bytes
        val requiredSize = width * height
        if (bytes.size < requiredSize) {
            bytes = ByteArray(requiredSize)
        }
        val duplicate = buffer.duplicate()
        val basePosition = duplicate.position()
        if (rowStride == width) {
            duplicate.get(bytes, 0, requiredSize.coerceAtMost(duplicate.remaining()))
        } else {
            for (row in 0 until height) {
                val rowStart = basePosition + row * rowStride
                if (rowStart >= duplicate.limit()) break
                duplicate.position(rowStart)
                val toRead = width.coerceAtMost(duplicate.remaining())
                if (toRead <= 0) break
                duplicate.get(bytes, row * width, toRead)
            }
        }
        return bytes
    }
}

private fun decodeQrFromImage(
    image: ImageProxy,
    reader: QRCodeReader,
    hints: Map<DecodeHintType, Any>,
    scratchBuffer: LuminanceScratchBuffer,
): String? {
    val plane = image.planes.firstOrNull() ?: return null
    val width = image.width
    val height = image.height
    if (width <= 0 || height <= 0) return null

    val yBytes =
        scratchBuffer.copyFrom(
            buffer = plane.buffer,
            width = width,
            height = height,
            rowStride = plane.rowStride,
        )
    if (yBytes.size < width * height) return null

    val source = PlanarYUVLuminanceSource(yBytes, width, height, 0, 0, width, height, false)
    val bitmap = BinaryBitmap(HybridBinarizer(source))
    return try {
        reader.decode(bitmap, hints).text
    } catch (_: ReaderException) {
        null
    } finally {
        reader.reset()
    }
}
