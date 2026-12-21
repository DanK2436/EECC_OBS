package cd.eecc.tv

import android.os.SystemClock
import okhttp3.Call
import okhttp3.Callback
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.net.URLEncoder
import java.util.concurrent.Executors
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.ScheduledFuture
import java.util.concurrent.TimeUnit

/** Une entrée de la table Supabase live_feed. */
data class LiveFeedEvent(
    val id: Long,
    val kind: String,
    val title: String,
    val body: String,
    /** Âge de l'entrée en secondes (0 pour le temps réel). */
    val ageSeconds: Int,
)

/**
 * Écoute la table live_feed de Supabase.
 *
 * 1. Temps réel : connexion WebSocket à Supabase Realtime (protocole Phoenix),
 *    abonnement aux insertions dans public.live_feed, battement de cœur toutes
 *    les 30 s, reconnexion automatique (5 s, 10 s, 30 s… jusqu'à 5 min).
 * 2. Repli : tant que le temps réel ne marche pas, interrogation de
 *    get_live_feed() toutes les 2 minutes ; sinon une fois par quart d'heure
 *    par sécurité, et à chaque reconnexion pour rattraper ce qui a été manqué.
 *
 * Tout l'état est manipulé sur un seul fil (executor).
 */
class LiveFeedWatcher(
    private val baseUrl: String,
    private val apiKey: String,
    private var lastId: Long,
    private val onEvent: (LiveFeedEvent) -> Unit,
    private val onLastId: (Long) -> Unit,
) {
    private val executor = Executors.newSingleThreadScheduledExecutor()
    private val client = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.MILLISECONDS)
        .build()
    private val restClient = client.newBuilder()
        .readTimeout(20, TimeUnit.SECONDS)
        .build()

    private var socket: WebSocket? = null
    private var socketGeneration = 0
    private var joined = false
    private var refCounter = 0
    private var joinRef: String? = null
    private var pendingHeartbeat: String? = null
    private var reconnectAttempts = 0
    private var reconnectTask: ScheduledFuture<*>? = null
    private var heartbeatTask: ScheduledFuture<*>? = null
    private var pollTask: ScheduledFuture<*>? = null
    private var lastPollAt = 0L
    private var polling = false
    private var stopped = false

    fun start() = post {
        connect()
        pollTask = executor.scheduleWithFixedDelay(Runnable { pollIfDue() }, 3L, 30L, TimeUnit.SECONDS)
    }

    fun stop() = post {
        stopped = true
        reconnectTask?.cancel(false)
        heartbeatTask?.cancel(false)
        pollTask?.cancel(false)
        socketGeneration++
        socket?.close(1000, "stop")
        socket = null
        executor.shutdown()
        client.dispatcher.executorService.shutdown()
        client.connectionPool.evictAll()
    }

    /** Le réseau est revenu : reconnexion immédiate et rattrapage. */
    fun onNetworkAvailable() = post {
        if (stopped) return@post
        if (socket == null) {
            reconnectTask?.cancel(false)
            reconnectAttempts = 0
            connect()
        }
        if (SystemClock.elapsedRealtime() - lastPollAt > 10_000L) poll()
    }

    // ---------------------------------------------------------------- temps réel

    private fun connect() {
        if (stopped) return
        socket?.cancel()
        joined = false
        pendingHeartbeat = null
        heartbeatTask?.cancel(false)
        val generation = ++socketGeneration
        val wsUrl = baseUrl.replaceFirst("https://", "wss://").replaceFirst("http://", "ws://") +
            "/realtime/v1/websocket?apikey=" + URLEncoder.encode(apiKey, "UTF-8") + "&vsn=1.0.0"
        val request = try {
            Request.Builder().url(wsUrl).build()
        } catch (e: IllegalArgumentException) {
            return
        }
        socket = client.newWebSocket(request, object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) =
                post { if (generation == socketGeneration) onOpened() }

            override fun onMessage(webSocket: WebSocket, text: String) =
                post { if (generation == socketGeneration) onText(text) }

            override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
                webSocket.close(1000, null)
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) =
                post { if (generation == socketGeneration) onDisconnected() }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) =
                post { if (generation == socketGeneration) onDisconnected() }
        })
    }

    private fun onOpened() {
        val ref = nextRef()
        joinRef = ref
        val config = JSONObject()
            .put("broadcast", JSONObject().put("ack", false).put("self", false))
            .put("presence", JSONObject().put("key", "").put("enabled", false))
            .put(
                "postgres_changes",
                JSONArray().put(
                    JSONObject().put("event", "INSERT").put("schema", "public").put("table", "live_feed"),
                ),
            )
            .put("private", false)
        val payload = JSONObject().put("config", config).put("access_token", apiKey)
        send(
            JSONObject()
                .put("topic", TOPIC)
                .put("event", "phx_join")
                .put("payload", payload)
                .put("ref", ref)
                .put("join_ref", ref),
        )
        heartbeatTask?.cancel(false)
        heartbeatTask = executor.scheduleWithFixedDelay(Runnable { heartbeat() }, HEARTBEAT_S, HEARTBEAT_S, TimeUnit.SECONDS)
    }

    private fun heartbeat() {
        if (stopped || socket == null) return
        if (pendingHeartbeat != null) {
            // Pas de réponse au battement précédent : la connexion est morte.
            onDisconnected()
            return
        }
        val ref = nextRef()
        pendingHeartbeat = ref
        send(JSONObject().put("topic", "phoenix").put("event", "heartbeat").put("payload", JSONObject()).put("ref", ref))
    }

    private fun onText(text: String) {
        val message = try {
            JSONObject(text)
        } catch (e: Exception) {
            return
        }
        val event = message.optString("event")
        val topic = message.optString("topic")
        val payload = message.optJSONObject("payload")
        when (event) {
            "phx_reply" -> {
                val replyRef = message.optString("ref")
                if (topic == "phoenix") {
                    if (replyRef == pendingHeartbeat) pendingHeartbeat = null
                } else if (topic == TOPIC && replyRef == joinRef) {
                    if (payload?.optString("status") == "ok") {
                        joined = true
                        reconnectAttempts = 0
                        poll() // rattrape ce qui a pu être manqué pendant la coupure
                    } else {
                        realtimeRefused()
                    }
                }
            }
            "system" -> if (topic == TOPIC && payload?.optString("status") == "error") realtimeRefused()
            "postgres_changes" -> if (topic == TOPIC) {
                val record = payload?.optJSONObject("data")?.optJSONObject("record") ?: return
                deliver(record, ageSeconds = 0)
            }
            "phx_error", "phx_close" -> if (topic == TOPIC) onDisconnected()
        }
    }

    private fun onDisconnected() {
        socketGeneration++ // ignore les derniers rappels de l'ancienne connexion
        socket?.cancel()
        socket = null
        joined = false
        pendingHeartbeat = null
        heartbeatTask?.cancel(false)
        heartbeatTask = null
        if (stopped) return
        if (reconnectTask?.isDone == false) return
        val delay = BACKOFF_S[minOf(reconnectAttempts, BACKOFF_S.size - 1)]
        reconnectAttempts++
        reconnectTask = executor.schedule(Runnable { connect() }, delay, TimeUnit.SECONDS)
    }

    /** Temps réel refusé (table pas publiée, clé refusée…) : interrogation seule, nouvel essai dans 10 min. */
    private fun realtimeRefused() {
        socketGeneration++
        socket?.close(1000, null)
        socket = null
        joined = false
        pendingHeartbeat = null
        heartbeatTask?.cancel(false)
        heartbeatTask = null
        reconnectTask?.cancel(false)
        reconnectAttempts = BACKOFF_S.size - 1
        if (!stopped) reconnectTask = executor.schedule(Runnable { connect() }, REALTIME_RETRY_S, TimeUnit.SECONDS)
    }

    private fun send(message: JSONObject) {
        socket?.send(message.toString())
    }

    private fun nextRef(): String {
        refCounter = if (refCounter == Int.MAX_VALUE) 1 else refCounter + 1
        return refCounter.toString()
    }

    // -------------------------------------------------------------- interrogation

    private fun pollIfDue() {
        if (stopped) return
        val interval = if (joined) SAFETY_POLL_MS else FALLBACK_POLL_MS
        if (SystemClock.elapsedRealtime() - lastPollAt >= interval) poll()
    }

    private fun poll() {
        if (polling || stopped) return
        polling = true
        lastPollAt = SystemClock.elapsedRealtime()
        val body = JSONObject().put("p_after_id", lastId).toString().toRequestBody(JSON_TYPE)
        val request = try {
            Request.Builder()
                .url("$baseUrl/rest/v1/rpc/get_live_feed")
                .header("apikey", apiKey)
                .header("Authorization", "Bearer $apiKey")
                .post(body)
                .build()
        } catch (e: IllegalArgumentException) {
            polling = false
            return
        }
        restClient.newCall(request).enqueue(object : Callback {
            override fun onFailure(call: Call, e: IOException) = post { polling = false }

            override fun onResponse(call: Call, response: Response) {
                val text = try {
                    response.use { if (it.isSuccessful) it.body?.string() else null }
                } catch (e: IOException) {
                    null
                }
                post {
                    polling = false
                    val rows = try {
                        if (text == null) null else JSONArray(text)
                    } catch (e: Exception) {
                        null
                    } ?: return@post
                    for (i in 0 until rows.length()) {
                        val row = rows.optJSONObject(i) ?: continue
                        deliver(row, ageSeconds = row.optInt("age_seconds", 0))
                    }
                }
            }
        })
    }

    private fun deliver(row: JSONObject, ageSeconds: Int) {
        val id = row.optLong("id", 0L)
        if (id <= lastId) return // déjà reçu (temps réel et interrogation se recoupent)
        lastId = id
        onLastId(id)
        onEvent(LiveFeedEvent(id, row.text("kind"), row.text("title"), row.text("body"), ageSeconds))
    }

    private fun JSONObject.text(name: String): String = if (isNull(name)) "" else optString(name, "")

    private fun post(block: () -> Unit) {
        try {
            executor.execute { block() }
        } catch (e: RejectedExecutionException) {
            // Veille arrêtée.
        }
    }

    private companion object {
        const val TOPIC = "realtime:eecc-live-feed"
        const val HEARTBEAT_S = 30L
        const val REALTIME_RETRY_S = 600L
        const val FALLBACK_POLL_MS = 2 * 60_000L
        const val SAFETY_POLL_MS = 15 * 60_000L
        val BACKOFF_S = longArrayOf(5, 10, 30, 60, 120, 300)
        val JSON_TYPE = "application/json; charset=utf-8".toMediaType()
    }
}
