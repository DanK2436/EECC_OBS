package cd.eecc.camera

import android.annotation.TargetApi
import android.media.Image
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import java.nio.Buffer
import java.util.ArrayDeque

/** Image YUV 4:2:0 du capteur, plans copiés par le plugin caméra de Flutter. */
class YuvFrame(
    val y: ByteArray,
    val u: ByteArray,
    val v: ByteArray,
    val width: Int,
    val height: Int,
    val yRowStride: Int,
    val uRowStride: Int,
    val uPixelStride: Int,
    val vRowStride: Int,
    val vPixelStride: Int,
    val ptsUs: Long,
)

/**
 * Encodeur H.264 matériel (MediaCodec) pour EECC Caméra.
 *
 * Entrée : les images YUV du capteur. Sortie : des unités NAL Annex-B, rangées en
 * paramètres (SPS/PPS), images clés et images intermédiaires. Profil baseline (pas
 * d'images B, donc pas de réordonnancement côté régie), débit constant si possible,
 * une image clé par seconde.
 *
 * Mode asynchrone de MediaCodec (Android 6+) : toutes les opérations sur le codec
 * se font sur un fil dédié. S'il est occupé, l'image en attente est remplacée par la
 * plus récente : on perd une image plutôt que d'accumuler du retard.
 */
@TargetApi(Build.VERSION_CODES.M)
class H264Encoder(
    private val onOutput: (generation: Int, kind: Int, ptsUs: Long, data: ByteArray) -> Unit,
    private val onFailure: (generation: Int, message: String) -> Unit,
) {
    companion object {
        const val KIND_CONFIG = 1
        const val KIND_KEY = 2
        const val KIND_DELTA = 3

        private const val MIME = MediaFormat.MIMETYPE_VIDEO_AVC
        private const val FLEXIBLE = MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible

        fun isSupported(): Boolean =
            Build.VERSION.SDK_INT >= Build.VERSION_CODES.M && findEncoder() != null

        /** Encodeurs H.264 qui acceptent le YUV « flexible » : matériels d'abord, logiciels en dernier recours. */
        private fun findEncoder(): MediaCodecInfo? {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M) return null
            val candidates = try {
                MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.filter { info ->
                    info.isEncoder &&
                        info.supportedTypes.any { it.equals(MIME, ignoreCase = true) } &&
                        acceptsFlexibleYuv(info)
                }
            } catch (_: Exception) {
                emptyList()
            }
            return candidates.firstOrNull { !isSoftware(it) } ?: candidates.firstOrNull()
        }

        private fun acceptsFlexibleYuv(info: MediaCodecInfo): Boolean = try {
            info.getCapabilitiesForType(MIME).colorFormats.contains(FLEXIBLE)
        } catch (_: Exception) {
            false
        }

        private fun isSoftware(info: MediaCodecInfo): Boolean {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) return info.isSoftwareOnly
            val name = info.name.lowercase()
            return name.startsWith("omx.google.") || name.startsWith("c2.android.") || name.contains(".sw.")
        }
    }

    @Volatile
    private var session: Session? = null
    private var generation = 0

    /** Démarre (ou redémarre) l'encodeur. Retourne le numéro de session, 0 en cas d'échec. */
    fun start(width: Int, height: Int, fps: Int, bitrate: Int): Int {
        stop()
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.M || width <= 0 || height <= 0) return 0
        val info = findEncoder() ?: return 0
        val caps = try {
            info.getCapabilitiesForType(MIME)
        } catch (_: Exception) {
            return 0
        }
        val video = caps.videoCapabilities
        if (video != null && !video.isSizeSupported(width, height)) return 0
        val id = ++generation
        val opened = Session.open(id, info.name, caps, width, height, fps, bitrate, advanced = true, onOutput, onFailure)
            ?: Session.open(id, info.name, caps, width, height, fps, bitrate, advanced = false, onOutput, onFailure)
            ?: return 0
        session = opened
        return id
    }

    fun encode(frame: YuvFrame): Boolean = session?.submit(frame) ?: false

    fun requestKeyFrame() {
        session?.setParameter(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME, 0)
    }

    fun setBitrate(bitrate: Int) {
        session?.setParameter(MediaCodec.PARAMETER_KEY_VIDEO_BITRATE, bitrate)
    }

    fun stop() {
        val current = session
        session = null
        current?.close()
    }

    /** Un codec, son fil et son état. Une nouvelle session à chaque démarrage. */
    private class Session private constructor(
        private val id: Int,
        private val thread: HandlerThread,
        private val handler: Handler,
        private val onOutput: (Int, Int, Long, ByteArray) -> Unit,
        private val onFailure: (Int, String) -> Unit,
    ) : MediaCodec.Callback() {
        // Tout ce qui suit n'est lu et écrit que sur le fil de la session.
        private var codec: MediaCodec? = null
        private val freeInputs = ArrayDeque<Int>()
        private var pending: YuvFrame? = null
        private var formatConfig: ByteArray? = null
        private var configSent = false

        @Volatile
        private var closed = false

        companion object {
            fun open(
                id: Int,
                name: String,
                caps: MediaCodecInfo.CodecCapabilities,
                width: Int,
                height: Int,
                fps: Int,
                bitrate: Int,
                advanced: Boolean,
                onOutput: (Int, Int, Long, ByteArray) -> Unit,
                onFailure: (Int, String) -> Unit,
            ): Session? {
                val thread = HandlerThread("eecc-h264-$id").apply { start() }
                val handler = Handler(thread.looper)
                val session = Session(id, thread, handler, onOutput, onFailure)
                var codec: MediaCodec? = null
                return try {
                    val created = MediaCodec.createByCodecName(name)
                    codec = created
                    created.setCallback(session, handler)
                    created.configure(buildFormat(caps, width, height, fps, bitrate, advanced), null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
                    session.codec = created
                    created.start()
                    session
                } catch (_: Exception) {
                    session.closed = true
                    try {
                        codec?.release()
                    } catch (_: Exception) {
                    }
                    thread.quitSafely()
                    null
                }
            }

            private fun buildFormat(
                caps: MediaCodecInfo.CodecCapabilities,
                width: Int,
                height: Int,
                fps: Int,
                bitrate: Int,
                advanced: Boolean,
            ): MediaFormat {
                val format = MediaFormat.createVideoFormat(MIME, width, height)
                format.setInteger(MediaFormat.KEY_COLOR_FORMAT, FLEXIBLE)
                format.setInteger(MediaFormat.KEY_BIT_RATE, bitrate)
                format.setInteger(MediaFormat.KEY_FRAME_RATE, fps.coerceIn(10, 60))
                format.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 1)
                if (!advanced) return format

                // Temps réel : priorité haute, pas d'images B, latence minimale.
                format.setInteger(MediaFormat.KEY_PRIORITY, 0)
                val baseline = MediaCodecInfo.CodecProfileLevel.AVCProfileBaseline
                val level = caps.profileLevels.filter { it.profile == baseline }.maxOfOrNull { it.level }
                if (level != null) {
                    format.setInteger(MediaFormat.KEY_PROFILE, baseline)
                    format.setInteger(MediaFormat.KEY_LEVEL, level)
                }
                val encoder = caps.encoderCapabilities
                if (encoder != null && encoder.isBitrateModeSupported(MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR)) {
                    format.setInteger(MediaFormat.KEY_BITRATE_MODE, MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_CBR)
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    format.setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    format.setInteger(MediaFormat.KEY_LATENCY, 1)
                }
                return format
            }
        }

        fun submit(frame: YuvFrame): Boolean {
            if (closed) return false
            return handler.post {
                if (closed) return@post
                pending = frame
                feed()
            }
        }

        fun setParameter(key: String, value: Int) {
            if (closed) return
            handler.post {
                if (closed) return@post
                try {
                    codec?.setParameters(Bundle().apply { putInt(key, value) })
                } catch (_: Exception) {
                }
            }
        }

        fun close() {
            if (closed) return
            closed = true
            handler.post {
                val current = codec
                codec = null
                pending = null
                freeInputs.clear()
                try {
                    current?.stop()
                } catch (_: Exception) {
                }
                try {
                    current?.release()
                } catch (_: Exception) {
                }
            }
            thread.quitSafely()
        }

        private fun fail(message: String) {
            if (closed) return
            onFailure(id, message)
        }

        private fun feed() {
            val current = codec ?: return
            val frame = pending ?: return
            val index = freeInputs.pollFirst() ?: return
            pending = null
            try {
                // La capacité se lit avant getInputImage : après, l'ancien tampon ne doit plus servir.
                val capacity = current.getInputBuffer(index)?.capacity() ?: 0
                val image = current.getInputImage(index)
                if (image == null || capacity <= 0) {
                    current.queueInputBuffer(index, 0, 0, frame.ptsUs, 0)
                    fail("L'encodeur H.264 n'accepte pas les images de la caméra.")
                    return
                }
                YuvCopy.toImage(frame, image)
                current.queueInputBuffer(index, 0, capacity, frame.ptsUs, 0)
            } catch (e: Exception) {
                fail("Encodeur H.264 : ${e.message ?: e.javaClass.simpleName}")
            }
        }

        override fun onInputBufferAvailable(mc: MediaCodec, index: Int) {
            if (closed || mc !== codec) return
            freeInputs.addLast(index)
            feed()
        }

        override fun onOutputBufferAvailable(mc: MediaCodec, index: Int, info: MediaCodec.BufferInfo) {
            if (closed || mc !== codec) return
            try {
                val buffer = mc.getOutputBuffer(index)
                if (buffer != null && info.size > 0) {
                    // Appels via Buffer : ByteBuffer.position(int) n'existe qu'à partir d'Android 14.
                    val view: Buffer = buffer
                    view.position(info.offset)
                    view.limit(info.offset + info.size)
                    val data = ByteArray(info.size)
                    buffer.get(data)
                    emit(info.flags, info.presentationTimeUs, data)
                }
                mc.releaseOutputBuffer(index, false)
            } catch (e: Exception) {
                fail("Encodeur H.264 : ${e.message ?: e.javaClass.simpleName}")
            }
        }

        override fun onError(mc: MediaCodec, e: MediaCodec.CodecException) {
            if (closed || mc !== codec) return
            fail("Encodeur H.264 en erreur (${e.diagnosticInfo ?: e.message}).")
        }

        override fun onOutputFormatChanged(mc: MediaCodec, format: MediaFormat) {
            if (closed || mc !== codec) return
            // Certains encodeurs ne donnent SPS/PPS que dans le format de sortie (csd-0, csd-1).
            formatConfig = parameterSetsOf(format)
        }

        private fun emit(flags: Int, ptsUs: Long, data: ByteArray) {
            when {
                flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG != 0 -> {
                    configSent = true
                    onOutput(id, KIND_CONFIG, ptsUs, data)
                }
                flags and MediaCodec.BUFFER_FLAG_KEY_FRAME != 0 -> {
                    val config = formatConfig
                    if (!configSent && config != null) {
                        configSent = true
                        onOutput(id, KIND_CONFIG, ptsUs, config)
                    }
                    onOutput(id, KIND_KEY, ptsUs, data)
                }
                else -> onOutput(id, KIND_DELTA, ptsUs, data)
            }
        }

        private fun parameterSetsOf(format: MediaFormat): ByteArray? {
            val parts = listOf("csd-0", "csd-1").mapNotNull { key ->
                if (!format.containsKey(key)) return@mapNotNull null
                val buffer = format.getByteBuffer(key) ?: return@mapNotNull null
                val bytes = ByteArray(buffer.remaining())
                buffer.duplicate().get(bytes)
                if (bytes.isEmpty()) null else withStartCode(bytes)
            }
            if (parts.isEmpty()) return null
            return parts.reduce { first, second -> first + second }
        }

        private fun withStartCode(bytes: ByteArray): ByteArray {
            val threeBytes = bytes.size >= 3 && bytes[0] == 0.toByte() && bytes[1] == 0.toByte() && bytes[2] == 1.toByte()
            val fourBytes = bytes.size >= 4 && bytes[0] == 0.toByte() && bytes[1] == 0.toByte() &&
                bytes[2] == 0.toByte() && bytes[3] == 1.toByte()
            return if (threeBytes || fourBytes) bytes else byteArrayOf(0, 0, 0, 1) + bytes
        }
    }
}

/** Recopie une image YUV 4:2:0 du capteur dans l'image d'entrée de l'encodeur, en respectant les pas de chacun. */
object YuvCopy {
    fun toImage(frame: YuvFrame, image: Image) {
        val planes = image.planes
        if (planes.size < 3) return
        val width = minOf(frame.width, image.width)
        val height = minOf(frame.height, image.height)
        copyPlane(frame.y, frame.yRowStride, 1, planes[0], width, height)
        copyPlane(frame.u, frame.uRowStride, frame.uPixelStride, planes[1], width / 2, height / 2)
        copyPlane(frame.v, frame.vRowStride, frame.vPixelStride, planes[2], width / 2, height / 2)
    }

    private fun copyPlane(
        source: ByteArray,
        sourceRowStride: Int,
        sourcePixelStride: Int,
        plane: Image.Plane,
        width: Int,
        height: Int,
    ) {
        val target = plane.buffer
        val targetView: Buffer = target
        val targetRowStride = plane.rowStride
        val targetPixelStride = plane.pixelStride
        val limit = targetView.limit()
        if (sourcePixelStride == 1 && targetPixelStride == 1) {
            // Plans compacts des deux côtés : copie ligne par ligne.
            for (row in 0 until height) {
                val from = row * sourceRowStride
                val to = row * targetRowStride
                val count = minOf(width, source.size - from, limit - to)
                if (count <= 0) return
                targetView.position(to)
                target.put(source, from, count)
            }
            return
        }
        // Chrominance entrelacée (NV12/NV21) d'un côté ou de l'autre : échantillon par échantillon.
        for (row in 0 until height) {
            var from = row * sourceRowStride
            var to = row * targetRowStride
            for (column in 0 until width) {
                if (from >= source.size || to >= limit) break
                target.put(to, source[from])
                from += sourcePixelStride
                to += targetPixelStride
            }
        }
    }
}
