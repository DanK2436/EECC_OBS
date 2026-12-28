package cd.eecc.tv

import android.content.Context
import android.content.SharedPreferences

/**
 * Réglages et constantes de la veille des directs.
 * Gardés côté Android pour que le service redémarre seul (démarrage du
 * téléphone, mise à jour de l'application) sans ouvrir EECC TV.
 */
object LiveWatch {
    const val EXTRA_ROUTE = "eecc_route"
    const val ROUTE_LIVE = "live"

    const val CHANNEL_WATCH = "eecc_watch"
    const val CHANNEL_LIVE = "eecc_live"
    const val CHANNEL_ACTIVITY = "eecc_live_activity"

    const val WATCH_NOTIFICATION_ID = 1001
    const val LIVE_NOTIFICATION_ID = 1002
    const val MESSAGES_NOTIFICATION_ID = 1003
    const val IMAGES_NOTIFICATION_ID = 1004

    /** Vrai quand EECC TV est à l'écran : pas d'alerte pour les messages et images. */
    @Volatile
    var appVisible = false

    private const val FILE = "eecc_live_watch"
    private const val KEY_ENABLED = "enabled"
    private const val KEY_URL = "supabase_url"
    private const val KEY_API_KEY = "supabase_key"
    private const val KEY_LAST_ID = "last_feed_id"

    private fun prefs(context: Context): SharedPreferences =
        context.applicationContext.getSharedPreferences(FILE, Context.MODE_PRIVATE)

    /** Activée par défaut ; l'interrupteur du profil la coupe. */
    fun isEnabled(context: Context): Boolean = prefs(context).getBoolean(KEY_ENABLED, true)

    fun setEnabled(context: Context, enabled: Boolean) {
        prefs(context).edit().putBoolean(KEY_ENABLED, enabled).apply()
    }

    fun saveConfig(context: Context, url: String, apiKey: String) {
        val address = url.trim().trimEnd('/')
        val previous = prefs(context).getString(KEY_URL, null)
        val editor = prefs(context).edit()
        // Chaque serveur numérote ses annonces : avec un autre serveur, on repart de zéro.
        if (previous != null && previous != address) editor.remove(KEY_LAST_ID)
        editor.putString(KEY_URL, address)
            .putString(KEY_API_KEY, apiKey.trim())
            .apply()
    }

    fun url(context: Context): String? =
        prefs(context).getString(KEY_URL, null)?.takeIf { it.isNotBlank() }

    fun apiKey(context: Context): String? =
        prefs(context).getString(KEY_API_KEY, null)?.takeIf { it.isNotBlank() }

    fun lastFeedId(context: Context): Long = prefs(context).getLong(KEY_LAST_ID, 0L)

    fun setLastFeedId(context: Context, id: Long) {
        prefs(context).edit().putLong(KEY_LAST_ID, id).apply()
    }
}
