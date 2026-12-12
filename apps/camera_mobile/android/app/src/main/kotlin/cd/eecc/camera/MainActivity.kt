package cd.eecc.camera

import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import android.view.WindowManager
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodChannel
import java.io.ByteArrayOutputStream
import java.util.concurrent.Executors

class MainActivity: FlutterActivity() {
    private val encoderExecutor = Executors.newSingleThreadExecutor()

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        MethodChannel(flutterEngine.dartExecutor.binaryMessenger, "cd.eecc.camera/device")
            .setMethodCallHandler { call, result ->
                when (call.method) {
                    "keepAwake" -> {
                        val on = call.argument<Boolean>("on") == true
                        runOnUiThread {
                            if (on) window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                            else window.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
                        }
                        result.success(true)
                    }
                    "yuvToJpeg" -> {
                        val y = call.argument<ByteArray>("y")
                        val u = call.argument<ByteArray>("u")
                        val v = call.argument<ByteArray>("v")
                        val width = call.argument<Int>("width") ?: 0
                        val height = call.argument<Int>("height") ?: 0
                        val yRowStride = call.argument<Int>("yRowStride") ?: width
                        val uvRowStride = call.argument<Int>("uvRowStride") ?: width
                        val uvPixelStride = call.argument<Int>("uvPixelStride") ?: 1
                        val quality = call.argument<Int>("quality") ?: 80

                        if (y == null || u == null || v == null || width <= 0 || height <= 0) {
                            result.success(null)
                            return@setMethodCallHandler
                        }

                        encoderExecutor.execute {
                            try {
                                val nv21 = yuv420ToNv21(y, u, v, width, height, yRowStride, uvRowStride, uvPixelStride)
                                val image = YuvImage(nv21, ImageFormat.NV21, width, height, null)
                                val out = ByteArrayOutputStream()
                                image.compressToJpeg(Rect(0, 0, width, height), quality.coerceIn(40, 95), out)
                                val bytes = out.toByteArray()
                                runOnUiThread { result.success(bytes) }
                            } catch (_: Exception) {
                                runOnUiThread { result.success(null) }
                            }
                        }
                    }
                    "jpeg" -> {
                        val nv21 = call.argument<ByteArray>("nv21")
                        val width = call.argument<Int>("width") ?: 0
                        val height = call.argument<Int>("height") ?: 0
                        if (nv21 == null || width <= 0 || height <= 0) {
                            result.success(null)
                            return@setMethodCallHandler
                        }
                        encoderExecutor.execute {
                            try {
                                val image = YuvImage(nv21, ImageFormat.NV21, width, height, null)
                                val out = ByteArrayOutputStream()
                                image.compressToJpeg(Rect(0, 0, width, height), 80, out)
                                val bytes = out.toByteArray()
                                runOnUiThread { result.success(bytes) }
                            } catch (_: Exception) {
                                runOnUiThread { result.success(null) }
                            }
                        }
                    }
                    else -> result.notImplemented()
                }
            }
    }

    private fun yuv420ToNv21(
        y: ByteArray,
        u: ByteArray,
        v: ByteArray,
        width: Int,
        height: Int,
        yRowStride: Int,
        uvRowStride: Int,
        uvPixelStride: Int
    ): ByteArray {
        val nv21 = ByteArray(width * height + (width * height) / 2)
        var pos = 0
        if (yRowStride == width && y.size >= width * height) {
            System.arraycopy(y, 0, nv21, 0, width * height)
            pos = width * height
        } else {
            for (row in 0 until height) {
                val srcOffset = row * yRowStride
                val copyLen = minOf(width, y.size - srcOffset)
                if (copyLen > 0) {
                    System.arraycopy(y, srcOffset, nv21, pos, copyLen)
                }
                pos += width
            }
        }

        val halfHeight = height / 2
        val halfWidth = width / 2
        for (row in 0 until halfHeight) {
            val rowStart = row * uvRowStride
            for (col in 0 until halfWidth) {
                val idx = rowStart + col * uvPixelStride
                if (pos + 1 >= nv21.size) return nv21
                nv21[pos++] = if (idx < v.size) v[idx] else 128.toByte()
                nv21[pos++] = if (idx < u.size) u[idx] else 128.toByte()
            }
        }
        return nv21
    }

    override fun onDestroy() {
        encoderExecutor.shutdownNow()
        super.onDestroy()
    }
}
