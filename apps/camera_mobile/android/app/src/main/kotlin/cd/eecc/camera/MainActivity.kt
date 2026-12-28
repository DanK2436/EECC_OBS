package cd.eecc.camera

import android.Manifest
import android.content.pm.PackageManager
import android.graphics.ImageFormat
import android.graphics.Rect
import android.graphics.YuvImage
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.view.WindowManager
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.EventChannel
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel
import java.io.ByteArrayOutputStream
import java.util.concurrent.Executors

class MainActivity: FlutterActivity() {
    private val encoderExecutor = Executors.newSingleThreadExecutor()
    private val mainHandler = Handler(Looper.getMainLooper())
    private var h264Events: EventChannel.EventSink? = null
    private var h264Encoder: H264Encoder? = null
    private var audioEvents: EventChannel.EventSink? = null
    private var pendingMicrophoneStart: MethodChannel.Result? = null

    companion object {
        private const val MICROPHONE_PERMISSION_REQUEST = 4801
    }

    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        configureH264(flutterEngine)
        configureMicrophone(flutterEngine)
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

    /**
     * Flux vidéo continu : encodeur H.264 matériel. Les sorties (unités NAL) repartent
     * vers Dart par un EventChannel, qui les envoie à la régie sur le WebSocket.
     */
    private fun configureH264(flutterEngine: FlutterEngine) {
        val messenger = flutterEngine.dartExecutor.binaryMessenger
        EventChannel(messenger, "cd.eecc.camera/h264/packets").setStreamHandler(object : EventChannel.StreamHandler {
            override fun onListen(arguments: Any?, events: EventChannel.EventSink?) {
                h264Events = events
            }

            override fun onCancel(arguments: Any?) {
                h264Events = null
            }
        })

        MethodChannel(messenger, "cd.eecc.camera/h264").setMethodCallHandler { call, result ->
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) {
                // Android 5 : pas de MediaCodec asynchrone, la caméra reste en images JPEG.
                when (call.method) {
                    "isSupported" -> result.success(false)
                    "start" -> result.success(0)
                    "encode" -> result.success(false)
                    "requestKeyFrame", "setBitrate", "stop" -> result.success(null)
                    else -> result.notImplemented()
                }
                return@setMethodCallHandler
            }
            when (call.method) {
                "isSupported" -> result.success(H264Encoder.isSupported())
                "start" -> {
                    val width = call.argument<Int>("width") ?: 0
                    val height = call.argument<Int>("height") ?: 0
                    val fps = call.argument<Int>("fps") ?: 30
                    val bitrate = call.argument<Int>("bitrate") ?: 4_000_000
                    val encoder = h264Encoder ?: H264Encoder(
                        onOutput = { generation, kind, ptsUs, data ->
                            mainHandler.post {
                                h264Events?.success(hashMapOf<String, Any>(
                                    "gen" to generation,
                                    "kind" to kind,
                                    "ptsUs" to ptsUs,
                                    "data" to data,
                                ))
                            }
                        },
                        onFailure = { generation, message ->
                            mainHandler.post {
                                h264Events?.success(hashMapOf<String, Any>("gen" to generation, "error" to message))
                            }
                        },
                    ).also { h264Encoder = it }
                    result.success(encoder.start(width, height, fps, bitrate))
                }
                "encode" -> {
                    val frame = yuvFrameOf(call)
                    val encoder = h264Encoder
                    result.success(frame != null && encoder != null && encoder.encode(frame))
                }
                "requestKeyFrame" -> {
                    h264Encoder?.requestKeyFrame()
                    result.success(null)
                }
                "setBitrate" -> {
                    val bitrate = call.argument<Int>("bitrate") ?: 0
                    if (bitrate > 0) h264Encoder?.setBitrate(bitrate)
                    result.success(null)
                }
                "stop" -> {
                    h264Encoder?.stop()
                    result.success(null)
                }
                else -> result.notImplemented()
            }
        }
    }

    /**
     * Son du téléphone : PCM 16 bits 48 kHz mono par blocs de 20 ms, horodaté avec la même
     * horloge que les images. L'autorisation micro est demandée au premier démarrage.
     */
    private fun configureMicrophone(flutterEngine: FlutterEngine) {
        val messenger = flutterEngine.dartExecutor.binaryMessenger
        EventChannel(messenger, "cd.eecc.camera/audio/packets").setStreamHandler(object : EventChannel.StreamHandler {
            override fun onListen(arguments: Any?, events: EventChannel.EventSink?) {
                audioEvents = events
            }

            override fun onCancel(arguments: Any?) {
                audioEvents = null
            }
        })

        MethodChannel(messenger, "cd.eecc.camera/audio").setMethodCallHandler { call, result ->
            when (call.method) {
                "start" -> {
                    if (hasMicrophonePermission()) {
                        result.success(microphone.start())
                    } else if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
                        // Réponse donnée dans onRequestPermissionsResult.
                        pendingMicrophoneStart?.success(0)
                        pendingMicrophoneStart = result
                        requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), MICROPHONE_PERMISSION_REQUEST)
                    } else {
                        result.success(0)
                    }
                }
                "stop" -> {
                    microphone.stop()
                    result.success(null)
                }
                else -> result.notImplemented()
            }
        }
    }

    private val microphone by lazy {
        PhoneMicrophone(
            onChunk = { generation, ptsUs, pcm, level ->
                mainHandler.post {
                    audioEvents?.success(hashMapOf<String, Any>(
                        "gen" to generation,
                        "ptsUs" to ptsUs,
                        "data" to pcm,
                        "level" to level,
                    ))
                }
            },
            onFailure = { generation, message ->
                mainHandler.post {
                    audioEvents?.success(hashMapOf<String, Any>("gen" to generation, "error" to message))
                }
            },
        )
    }

    private fun hasMicrophonePermission(): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.M ||
            checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode != MICROPHONE_PERMISSION_REQUEST) return
        val pending = pendingMicrophoneStart ?: return
        pendingMicrophoneStart = null
        val granted = grantResults.isNotEmpty() && grantResults[0] == PackageManager.PERMISSION_GRANTED
        pending.success(if (granted) microphone.start() else 0)
    }

    private fun yuvFrameOf(call: MethodCall): YuvFrame? {
        val y = call.argument<ByteArray>("y") ?: return null
        val u = call.argument<ByteArray>("u") ?: return null
        val v = call.argument<ByteArray>("v") ?: return null
        val width = call.argument<Int>("width") ?: 0
        val height = call.argument<Int>("height") ?: 0
        if (width <= 0 || height <= 0) return null
        // Horloge commune avec le micro : l'image et le son se recalent côté régie.
        val ptsUs = MediaClock.nowUs()
        return YuvFrame(
            y = y,
            u = u,
            v = v,
            width = width,
            height = height,
            yRowStride = call.argument<Int>("yRowStride") ?: width,
            uRowStride = call.argument<Int>("uRowStride") ?: (width / 2),
            uPixelStride = call.argument<Int>("uPixelStride") ?: 1,
            vRowStride = call.argument<Int>("vRowStride") ?: (width / 2),
            vPixelStride = call.argument<Int>("vPixelStride") ?: 1,
            ptsUs = ptsUs,
        )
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
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            h264Encoder?.stop()
        }
        h264Encoder = null
        microphone.stop()
        encoderExecutor.shutdownNow()
        super.onDestroy()
    }
}
