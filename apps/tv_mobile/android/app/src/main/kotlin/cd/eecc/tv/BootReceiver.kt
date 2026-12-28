package cd.eecc.tv

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent

/**
 * Relance la veille des directs au démarrage du téléphone et après une mise
 * à jour d'EECC TV, si l'interrupteur « Notifications de culte » est activé
 * et que l'application a déjà été ouverte une fois.
 */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        when (intent.action) {
            Intent.ACTION_BOOT_COMPLETED,
            Intent.ACTION_MY_PACKAGE_REPLACED,
            "android.intent.action.QUICKBOOT_POWERON",
            -> {
                if (LiveWatch.isEnabled(context) && LiveWatch.url(context) != null && LiveWatch.apiKey(context) != null) {
                    LiveWatchService.start(context)
                }
            }
        }
    }
}
