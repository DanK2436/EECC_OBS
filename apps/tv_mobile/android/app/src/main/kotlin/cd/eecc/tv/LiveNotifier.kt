package cd.eecc.tv

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat

/**
 * Notifications de la veille des directs. À utiliser sur le fil principal.
 *
 * - « Le culte commence en direct » : alerte avec son (canal « Cultes en direct »).
 * - Messages et images pendant le direct : une seule notification par type,
 *   mise à jour en silence (« 3 nouveaux messages… ») pour ne pas inonder le téléphone.
 */
class LiveNotifier(private val context: Context) {
    private val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
    private val handler = Handler(Looper.getMainLooper())

    private val messageLines = mutableListOf<String>()
    private var messageCount = 0
    private val imageLines = mutableListOf<String>()
    private var imageCount = 0

    private val lastPostAt = HashMap<Int, Long>()
    private val pending = HashMap<Int, Notification>()

    fun createChannels() {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        manager.createNotificationChannel(
            NotificationChannel(LiveWatch.CHANNEL_WATCH, "Veille des directs", NotificationManager.IMPORTANCE_LOW).apply {
                description = "Notification discrète tant qu'EECC TV veille les directs."
                setShowBadge(false)
            },
        )
        manager.createNotificationChannel(
            NotificationChannel(LiveWatch.CHANNEL_LIVE, "Cultes en direct", NotificationManager.IMPORTANCE_HIGH).apply {
                description = "Alerte quand le culte commence en direct."
            },
        )
        manager.createNotificationChannel(
            NotificationChannel(LiveWatch.CHANNEL_ACTIVITY, "Messages et images du direct", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Nouveaux messages et nouvelles images pendant le direct, regroupés."
            },
        )
    }

    /** Notification permanente du service (obligatoire pour un service de premier plan). */
    fun watchNotification(): Notification =
        NotificationCompat.Builder(context, LiveWatch.CHANNEL_WATCH)
            .setSmallIcon(R.drawable.ic_stat_live)
            .setColor(ContextCompat.getColor(context, R.color.eecc_notification))
            .setContentTitle("EECC TV veille les directs")
            .setContentText("Vous serez prévenu quand le culte commence.")
            .setOngoing(true)
            .setShowWhen(false)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setContentIntent(openApp(route = null, requestCode = 10))
            .build()

    fun liveStarted(title: String, speaker: String) {
        resetActivity()
        val details = listOf(title, speaker).filter { it.isNotBlank() }.joinToString(" · ")
        val text = if (details.isBlank()) "Appuyez pour regarder le culte." else "$details — appuyez pour regarder."
        post(
            LiveWatch.LIVE_NOTIFICATION_ID,
            NotificationCompat.Builder(context, LiveWatch.CHANNEL_LIVE)
                .setSmallIcon(R.drawable.ic_stat_live)
                .setColor(ContextCompat.getColor(context, R.color.eecc_notification))
                .setContentTitle("Le culte commence en direct")
                .setContentText(text)
                .setStyle(NotificationCompat.BigTextStyle().bigText(text))
                .setPriority(NotificationCompat.PRIORITY_HIGH)
                .setCategory(NotificationCompat.CATEGORY_EVENT)
                .setAutoCancel(true)
                .setContentIntent(openApp(LiveWatch.ROUTE_LIVE, 11))
                .build(),
        )
    }

    fun liveEnded() {
        manager.cancel(LiveWatch.LIVE_NOTIFICATION_ID)
        resetActivity()
    }

    fun message(author: String, text: String) {
        if (!isShowing(LiveWatch.MESSAGES_NOTIFICATION_ID)) {
            messageLines.clear()
            messageCount = 0
        }
        messageCount++
        addLine(messageLines, if (author.isBlank()) text else "$author : $text")
        val title = if (messageCount == 1) "Nouveau message sur le direct" else "$messageCount nouveaux messages sur le direct"
        post(LiveWatch.MESSAGES_NOTIFICATION_ID, activity(title, messageLines, messageCount, 12))
    }

    fun image(album: String, caption: String) {
        if (!isShowing(LiveWatch.IMAGES_NOTIFICATION_ID)) {
            imageLines.clear()
            imageCount = 0
        }
        imageCount++
        addLine(imageLines, caption.ifBlank { album.ifBlank { "Image publiée pendant le direct" } })
        val title = if (imageCount == 1) "Nouvelle image du direct" else "$imageCount nouvelles images du direct"
        post(LiveWatch.IMAGES_NOTIFICATION_ID, activity(title, imageLines, imageCount, 13))
    }

    private fun resetActivity() {
        messageLines.clear()
        messageCount = 0
        imageLines.clear()
        imageCount = 0
    }

    private fun addLine(lines: MutableList<String>, line: String) {
        lines.add(line.take(120))
        while (lines.size > 5) lines.removeAt(0)
    }

    private fun activity(title: String, lines: List<String>, count: Int, requestCode: Int): Notification {
        val style = NotificationCompat.InboxStyle().setBigContentTitle(title)
        lines.forEach { style.addLine(it) }
        return NotificationCompat.Builder(context, LiveWatch.CHANNEL_ACTIVITY)
            .setSmallIcon(R.drawable.ic_stat_live)
            .setColor(ContextCompat.getColor(context, R.color.eecc_notification))
            .setContentTitle(title)
            .setContentText(lines.lastOrNull() ?: "")
            .setStyle(style)
            .setNumber(count)
            // Un seul son ; les messages suivants mettent la notification à jour en silence.
            .setOnlyAlertOnce(true)
            .setAutoCancel(true)
            .setPriority(NotificationCompat.PRIORITY_DEFAULT)
            .setContentIntent(openApp(LiveWatch.ROUTE_LIVE, requestCode))
            .build()
    }

    private fun isShowing(id: Int): Boolean {
        if (pending.containsKey(id)) return true
        val last = lastPostAt[id]
        if (last != null && SystemClock.elapsedRealtime() - last < 3_000L) return true
        return try {
            manager.activeNotifications.any { it.id == id }
        } catch (e: Exception) {
            false
        }
    }

    private fun canNotify(): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) ==
            PackageManager.PERMISSION_GRANTED

    /** Android ignore les mises à jour trop rapprochées : on les regroupe (1,5 s minimum). */
    private fun post(id: Int, notification: Notification) {
        if (!canNotify()) return
        val now = SystemClock.elapsedRealtime()
        val wait = (lastPostAt[id] ?: 0L) + MIN_UPDATE_MS - now
        if (wait <= 0L && !pending.containsKey(id)) {
            lastPostAt[id] = now
            manager.notify(id, notification)
            return
        }
        val alreadyScheduled = pending.containsKey(id)
        pending[id] = notification
        if (!alreadyScheduled) {
            handler.postDelayed({
                val latest = pending.remove(id)
                if (latest != null && canNotify()) {
                    lastPostAt[id] = SystemClock.elapsedRealtime()
                    manager.notify(id, latest)
                }
            }, maxOf(wait, 0L))
        }
    }

    private fun openApp(route: String?, requestCode: Int): PendingIntent {
        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            if (route != null) putExtra(LiveWatch.EXTRA_ROUTE, route)
        }
        return PendingIntent.getActivity(
            context,
            requestCode,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
    }

    private companion object {
        const val MIN_UPDATE_MS = 1_500L
    }
}
