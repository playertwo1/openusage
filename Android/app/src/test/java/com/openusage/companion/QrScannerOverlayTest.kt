package com.openusage.companion

import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import com.google.zxing.qrcode.QRCodeWriter
import com.openusage.companion.ui.settings.BoundCameraSession
import com.openusage.companion.ui.settings.LuminanceScratchBuffer
import com.openusage.companion.ui.settings.QrScannerLifecycleGuard
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotSame
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.ByteBuffer
import java.util.concurrent.atomic.AtomicBoolean

class QrScannerOverlayTest {
    @Test
    fun lateProviderCallbackAfterDisposeSkipsBindingAndShutsDownExecutorOnce() {
        val events = mutableListOf<String>()
        val guard =
            QrScannerLifecycleGuard(
                shutdownExecutor = { events.add("shutdownExecutor") },
            )

        guard.dispose()
        assertTrue(guard.isDisposed)
        assertFalse(guard.shouldAnalyzeFrame())

        val bound =
            guard.onProviderReady {
                events.add("bind")
                BoundCameraSession(
                    clearAnalyzer = { events.add("clearAnalyzer") },
                    unbindAll = { events.add("unbindAll") },
                )
            }

        assertFalse(bound)
        assertEquals(listOf("shutdownExecutor"), events)
    }

    @Test
    fun disposeAfterBindClearsAnalyzerBeforeUnbindAllThenShutsDownExecutorAndIsIdempotent() {
        val events = mutableListOf<String>()
        val guard =
            QrScannerLifecycleGuard(
                shutdownExecutor = { events.add("shutdownExecutor") },
            )

        val bound =
            guard.onProviderReady {
                events.add("bind")
                BoundCameraSession(
                    clearAnalyzer = { events.add("clearAnalyzer") },
                    unbindAll = { events.add("unbindAll") },
                )
            }

        assertTrue(bound)
        assertTrue(guard.shouldAnalyzeFrame())

        guard.dispose()
        guard.dispose()

        assertEquals(
            listOf("bind", "clearAnalyzer", "unbindAll", "shutdownExecutor"),
            events,
        )
    }

    @Test
    fun dispatchDecodedQrRespectsDisposalAndHandledState() {
        val handled = AtomicBoolean(false)
        val guard =
            QrScannerLifecycleGuard(
                handled = handled,
                shutdownExecutor = {},
            )
        val received = mutableListOf<String>()

        // Rejected QR keeps scanning open.
        assertFalse(
            guard.dispatchDecodedQr("invalid") {
                received.add(it)
                false
            },
        )
        assertTrue(guard.shouldAnalyzeFrame())

        // Accepted QR marks handled and suppresses further callbacks.
        assertTrue(
            guard.dispatchDecodedQr("valid") {
                received.add(it)
                true
            },
        )
        assertFalse(guard.shouldAnalyzeFrame())
        assertFalse(
            guard.dispatchDecodedQr("duplicate") {
                received.add(it)
                true
            },
        )
        assertEquals(listOf("invalid", "valid"), received)
    }

    @Test
    fun dispatchDecodedQrSkipsCallbackAfterDispose() {
        val guard = QrScannerLifecycleGuard(shutdownExecutor = {})
        var invoked = false

        guard.dispose()
        assertFalse(
            guard.dispatchDecodedQr("late-qr") {
                invoked = true
                true
            },
        )
        assertFalse(invoked)
    }

    @Test
    fun luminanceScratchBufferReusesArrayForConstantOrSmallerDimensionsAndReallocatesWhenLarger() {
        val scratch = LuminanceScratchBuffer()

        val frame1 = ByteBuffer.wrap(byteArrayOf(1, 2, 3, 4, 5, 6))
        val firstBytes = scratch.copyFrom(frame1, width = 3, height = 2, rowStride = 3)
        assertEquals(6, firstBytes.size)
        assertArrayEquals(byteArrayOf(1, 2, 3, 4, 5, 6), firstBytes)

        val frame2 = ByteBuffer.wrap(byteArrayOf(10, 20, 30, 40, 50, 60))
        val secondBytes = scratch.copyFrom(frame2, width = 3, height = 2, rowStride = 3)
        assertSame(firstBytes, secondBytes)
        assertArrayEquals(byteArrayOf(10, 20, 30, 40, 50, 60), secondBytes)

        // Smaller frame reuses the existing buffer without reallocating.
        val smallerFrame = ByteBuffer.wrap(byteArrayOf(7, 8, 9, 10))
        val smallerBytes = scratch.copyFrom(smallerFrame, width = 2, height = 2, rowStride = 2)
        assertSame(firstBytes, smallerBytes)
        assertArrayEquals(byteArrayOf(7, 8, 9, 10), smallerBytes.copyOfRange(0, 4))

        // Larger frame reallocates to accommodate width * height.
        val largerFrame = ByteBuffer.wrap(byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8, 9))
        val largerBytes = scratch.copyFrom(largerFrame, width = 3, height = 3, rowStride = 3)
        assertNotSame(firstBytes, largerBytes)
        assertEquals(9, largerBytes.size)
        assertArrayEquals(byteArrayOf(1, 2, 3, 4, 5, 6, 7, 8, 9), largerBytes)
    }

    @Test
    fun luminanceScratchBufferCopiesStridedRowsCleanlyAndDecodesQrAcrossFrames() {
        val payload = "openusage://pair?host=http%3A%2F%2F192.168.1.5%3A8080&code=ABCD-1234"
        val width = 120
        val height = 120
        val paddingPerRow = 16
        val rowStride = width + paddingPerRow

        val bitMatrix = QRCodeWriter().encode(payload, BarcodeFormat.QR_CODE, width, height)
        val stridedPlane = ByteArray(rowStride * height) { 0x55.toByte() }
        for (y in 0 until height) {
            for (x in 0 until width) {
                stridedPlane[y * rowStride + x] = if (bitMatrix.get(x, y)) 0x00 else 0xFF.toByte()
            }
        }

        val scratch = LuminanceScratchBuffer()
        val reader = QRCodeReader()
        val hints =
            mapOf(
                DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE),
                DecodeHintType.TRY_HARDER to true,
            )

        val firstBuffer =
            scratch.copyFrom(
                buffer = ByteBuffer.wrap(stridedPlane),
                width = width,
                height = height,
                rowStride = rowStride,
            )
        val firstDecoded =
            reader
                .decode(
                    BinaryBitmap(
                        HybridBinarizer(
                            PlanarYUVLuminanceSource(firstBuffer, width, height, 0, 0, width, height, false),
                        ),
                    ),
                    hints,
                ).text
        reader.reset()

        val secondBuffer =
            scratch.copyFrom(
                buffer = ByteBuffer.wrap(stridedPlane),
                width = width,
                height = height,
                rowStride = rowStride,
            )
        val secondDecoded =
            reader
                .decode(
                    BinaryBitmap(
                        HybridBinarizer(
                            PlanarYUVLuminanceSource(secondBuffer, width, height, 0, 0, width, height, false),
                        ),
                    ),
                    hints,
                ).text
        reader.reset()

        assertSame(firstBuffer, secondBuffer)
        assertEquals(payload, firstDecoded)
        assertEquals(payload, secondDecoded)
    }
}
