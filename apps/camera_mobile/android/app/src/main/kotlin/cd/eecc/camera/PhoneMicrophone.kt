package cd.eecc.camera

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder

/**
 * Horloge commune à l'image et au son envoyés à la régie (microsecondes, monotone).
 * Les images H.264 et les blocs audio sont horodatés avec elle.
 */
object MediaClock {
    private val origin = System.nanoTime()

    fun nowUs(): Long = (System.nanoTime() - origin) / 1000L
}

/**
 * Micro du téléphone : PCM 16 bits, 48 kHz, mono, par blocs de 20 ms.
 * Chaque bloc est horodaté (début du bloc, horloge [MediaClock]) et accompagné de son
 * niveau (0 à 1, échelle de -60 à 0 dBFS) pour le vumètre.
 */
class PhoneMicrophone(
    private val onChunk: (generation: Int, ptsUs: Long, pcm: ByteArray, level: Double) -> Unit,
    private val onFailure: (generation: Int, message: String) -> Unit,
) {
    companion object {
        const val SAMPLE_RATE = 48_000
        const val CHANNELS = 1
        private const val CHUNK_SAMPLES = SAMPLE_RATE / 50 // 20 ms
    }

    @Volatile
    private var worker: Thread? = null

    @Volatile
    private var running = false

    @Volatile
    private var generation = 0

    /** Démarre la capture. Retourne le numéro de session, 0 si le micro ne s'ouvre pas. */
    fun start(): Int {
        stop()
        val record = open() ?: return 0
        val id = ++generation
        running = true
        val thread = Thread({ loop(id, record) }, "eecc-micro-$id")
        thread.priority = Thread.MAX_PRIORITY
        worker = thread
        thread.start()
        return id
    }

    fun stop() {
        running = false
        val thread = worker
        worker = null
        if (thread != null && thread !== Thread.currentThread()) {
            try {
                thread.join(300)
            } catch (_: InterruptedException) {
            }
        }
    }

    // L'autorisation RECORD_AUDIO est vérifiée (et demandée) par MainActivity avant start().
    @SuppressLint("MissingPermission")
    private fun open(): AudioRecord? {
        val minimum = AudioRecord.getMinBufferSize(SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        if (minimum <= 0) return null
        // Tampon d'au moins 100 ms pour ne rien perdre si le fil prend du retard.
        val size = maxOf(minimum, SAMPLE_RATE / 10 * 2)
        // Micro « caméscope » d'abord (réglé pour la vidéo), micro simple sinon.
        for (source in intArrayOf(MediaRecorder.AudioSource.CAMCORDER, MediaRecorder.AudioSource.MIC)) {
            val record = try {
                AudioRecord(source, SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, size)
            } catch (_: Exception) {
                null
            } ?: continue
            if (record.state == AudioRecord.STATE_INITIALIZED) return record
            record.release()
        }
        return null
    }

    private fun loop(id: Int, record: AudioRecord) {
        val samples = ShortArray(CHUNK_SAMPLES)
        try {
            record.startRecording()
            if (record.recordingState != AudioRecord.RECORDSTATE_RECORDING) {
                onFailure(id, "Le micro est utilisé par une autre application.")
                return
            }
            while (running && generation == id) {
                var filled = 0
                while (filled < samples.size && running) {
                    val read = record.read(samples, filled, samples.size - filled)
                    if (read < 0) {
                        onFailure(id, "Lecture du micro impossible (code $read).")
                        return
                    }
                    filled += read
                }
                if (!running || filled == 0) break
                // Horodatage du début du bloc : maintenant moins sa durée.
                val ptsUs = MediaClock.nowUs() - filled * 1_000_000L / SAMPLE_RATE
                onChunk(id, ptsUs, toLittleEndian(samples, filled), levelOf(samples, filled))
            }
        } catch (e: Exception) {
            onFailure(id, "Micro : ${e.message ?: e.javaClass.simpleName}")
        } finally {
            try {
                record.stop()
            } catch (_: Exception) {
            }
            record.release()
        }
    }

    private fun toLittleEndian(samples: ShortArray, count: Int): ByteArray {
        val bytes = ByteArray(count * 2)
        for (i in 0 until count) {
            val value = samples[i].toInt()
            bytes[i * 2] = (value and 0xFF).toByte()
            bytes[i * 2 + 1] = ((value shr 8) and 0xFF).toByte()
        }
        return bytes
    }

    private fun levelOf(samples: ShortArray, count: Int): Double {
        if (count == 0) return 0.0
        var sum = 0.0
        for (i in 0 until count) {
            val value = samples[i].toDouble()
            sum += value * value
        }
        val rms = Math.sqrt(sum / count) / 32768.0
        if (rms <= 0.0) return 0.0
        val db = 20.0 * Math.log10(rms)
        return ((db + 60.0) / 60.0).coerceIn(0.0, 1.0)
    }
}
