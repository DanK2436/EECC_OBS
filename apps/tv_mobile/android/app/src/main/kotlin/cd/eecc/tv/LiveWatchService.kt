package cd.eecc.tv

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Network
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import androidx.core.content.ContextCompat

/**
 * Service de premier plan « EECC TV veille les directs ».
 *
 * Reste actif quand l'application est fermée, redémarre avec le téléphone
 * (BootReceiver) et après une mise à jour de l'application. Il écoute la table
 * Supabase live_feed (LiveFeedWatcher) et affiche les notifications locales
 * (LiveNotifier) : début du direct, puis messages et images pendant le direct.
 *
 * Type « specialUse » (Android 14+) : pas de limite de durée, contrairement à
 * « dataSync » (6 h par jour sur Android 15), et il peut être relancé au
 * démarrage du téléphone. Voir apps/tv_mobile/README.md.
 */
class LiveWatchService : Service() {
    private val main = Handler(Looper.getMainLooper())
    private var notifier: LiveNotifier? = null
    private var watcher: LiveFeedWatcher? = null
    private var watched: Pair<String, String>? = null
    private var wakeLock: PowerManager.WakeLock? = null
    private var networkCallback: ConnectivityManager.NetworkCallback? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        notifier = LiveNotifier(this).also { it.createChannels() }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val n = notifier ?: LiveNotifier(this).also {
            it.createChannels()
            notifier = it
        }
        // Obligatoire dans les secondes qui suivent startForegroundService().
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                startForeground(
                    LiveWatch.WATCH_NOTIFICATION_ID,
                    n.watchNotification(),
                    ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE,
                )
            } else {
                startForeground(LiveWatch.WATCH_NOTIFICATION_ID, n.watchNotification())
            }
        } catch (e: Exception) {
            stopSelf()
            return START_NOT_STICKY
        }

        val url = LiveWatch.url(this)
        val apiKey = LiveWatch.apiKey(this)
        if (!LiveWatch.isEnabled(this) || url == null || apiKey == null) {
            stopSelf()
            return START_NOT_STICKY
        }
        // L'adresse du serveur a pu changer depuis que la veille tourne.
        if (watched != null && watched != url to apiKey) stopWatching()
        if (watcher == null) startWatching(url, apiKey)
        isRunning = true
        return START_STICKY
    }

    private fun startWatching(url: String, apiKey: String) {
        acquireWakeLock()
        val appContext = applicationContext
        val w = LiveFeedWatcher(
            baseUrl = url,
            apiKey = apiKey,
            lastId = LiveWatch.lastFeedId(appContext),
            onEvent = { event -> main.post { handle(event) } },
            // Une veille en train de s'arrêter n'écrit pas son numéro pour le nouveau serveur.
            onLastId = { id -> if (LiveWatch.url(appContext) == url) LiveWatch.setLastFeedId(appContext, id) },
        )
        watcher = w
        watched = url to apiKey
        w.start()
        registerNetworkCallback()
    }

    private fun handle(event: LiveFeedEvent) {
        val n = notifier ?: return
        when (event.kind) {
            // Une annonce de plus de 3 h (téléphone resté éteint) n'a plus d'intérêt.
            "live_started" -> if (event.ageSeconds <= 3 * 3600) n.liveStarted(event.title, event.body)
            "live_ended" -> n.liveEnded()
            // Messages et images : seulement s'ils sont récents et si EECC TV n'est pas à l'écran.
            "message" -> if (event.ageSeconds <= 600 && !LiveWatch.appVisible) n.message(event.title, event.body)
            "image" -> if (event.ageSeconds <= 600 && !LiveWatch.appVisible) n.image(event.title, event.body)
        }
    }

    /**
     * Sans ce verrou, le processeur s'endort écran éteint : le battement de cœur
     * Realtime s'arrête et Supabase coupe la connexion au bout d'une minute.
     * C'est le prix (en batterie) d'une veille permanente sans Firebase.
     */
    private fun acquireWakeLock() {
        if (wakeLock?.isHeld == true) return
        val power = getSystemService(Context.POWER_SERVICE) as PowerManager
        wakeLock = power.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "EeccTv:LiveWatch").apply {
            setReferenceCounted(false)
            acquire()
        }
    }

    private fun registerNetworkCallback() {
        val connectivity = getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager
        val callback = object : ConnectivityManager.NetworkCallback() {
            override fun onAvailable(network: Network) {
                watcher?.onNetworkAvailable()
            }
        }
        try {
            connectivity.registerDefaultNetworkCallback(callback)
            networkCallback = callback
        } catch (e: Exception) {
            // Sans ce rappel, la reconnexion se fait quand même, à intervalles.
        }
    }

    private fun stopWatching() {
        watcher?.stop()
        watcher = null
        watched = null
        networkCallback?.let {
            try {
                (getSystemService(Context.CONNECTIVITY_SERVICE) as ConnectivityManager).unregisterNetworkCallback(it)
            } catch (e: Exception) {
                // Déjà désinscrit.
            }
        }
        networkCallback = null
    }

    override fun onDestroy() {
        isRunning = false
        stopWatching()
        wakeLock?.let { if (it.isHeld) it.release() }
        wakeLock = null
        main.removeCallbacksAndMessages(null)
        super.onDestroy()
    }

    companion object {
        @Volatile
        var isRunning = false

        /** Démarre (ou rafraîchit) la veille. Faux si Android refuse le démarrage. */
        fun start(context: Context): Boolean = try {
            ContextCompat.startForegroundService(context, Intent(context, LiveWatchService::class.java))
            true
        } catch (e: Exception) {
            false
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, LiveWatchService::class.java))
        }
    }
}
