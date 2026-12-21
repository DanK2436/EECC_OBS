package cd.eecc.tv

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.core.app.NotificationManagerCompat
import io.flutter.embedding.android.FlutterActivity
import io.flutter.embedding.engine.FlutterEngine
import io.flutter.plugin.common.MethodCall
import io.flutter.plugin.common.MethodChannel

class MainActivity : FlutterActivity() {
    private var channel: MethodChannel? = null
    private var pendingPermission: MethodChannel.Result? = null

    // Pont avec Dart (lib/src/services/live_watch_service.dart).
    override fun configureFlutterEngine(flutterEngine: FlutterEngine) {
        super.configureFlutterEngine(flutterEngine)
        channel = MethodChannel(flutterEngine.dartExecutor.binaryMessenger, CHANNEL).apply {
            setMethodCallHandler { call, result -> onMethodCall(call, result) }
        }
    }

    override fun onResume() {
        super.onResume()
        LiveWatch.appVisible = true
    }

    override fun onPause() {
        LiveWatch.appVisible = false
        super.onPause()
    }

    // Appui sur une notification alors que l'application est déjà ouverte.
    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        if (intent.getStringExtra(LiveWatch.EXTRA_ROUTE) == LiveWatch.ROUTE_LIVE) {
            intent.removeExtra(LiveWatch.EXTRA_ROUTE)
            channel?.invokeMethod("openLive", null)
        }
    }

    private fun onMethodCall(call: MethodCall, result: MethodChannel.Result) {
        when (call.method) {
            "isEnabled" -> result.success(LiveWatch.isEnabled(this))
            "start" -> {
                val url = call.argument<String>("url")
                val apiKey = call.argument<String>("key")
                if (url.isNullOrBlank() || apiKey.isNullOrBlank()) {
                    result.success(false)
                    return
                }
                LiveWatch.saveConfig(this, url, apiKey)
                LiveWatch.setEnabled(this, true)
                result.success(LiveWatchService.start(this))
            }
            "stop" -> {
                LiveWatch.setEnabled(this, false)
                LiveWatchService.stop(this)
                result.success(true)
            }
            "notificationsAllowed" -> result.success(NotificationManagerCompat.from(this).areNotificationsEnabled())
            "requestNotificationPermission" -> requestNotificationPermission(result)
            "isIgnoringBatteryOptimizations" -> result.success(isIgnoringBatteryOptimizations())
            "requestIgnoreBatteryOptimizations" -> result.success(requestIgnoreBatteryOptimizations())
            // Application ouverte par un appui sur une notification du direct.
            "consumeLaunchRoute" -> {
                val route = intent?.getStringExtra(LiveWatch.EXTRA_ROUTE)
                intent?.removeExtra(LiveWatch.EXTRA_ROUTE)
                result.success(route)
            }
            else -> result.notImplemented()
        }
    }

    private fun requestNotificationPermission(result: MethodChannel.Result) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED
        ) {
            result.success(NotificationManagerCompat.from(this).areNotificationsEnabled())
            return
        }
        pendingPermission?.success(false)
        pendingPermission = result
        requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQUEST_NOTIFICATIONS)
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode == REQUEST_NOTIFICATIONS) {
            pendingPermission?.success(
                grantResults.isNotEmpty() && grantResults[0] == PackageManager.PERMISSION_GRANTED,
            )
            pendingPermission = null
        }
    }

    private fun isIgnoringBatteryOptimizations(): Boolean {
        val power = getSystemService(Context.POWER_SERVICE) as PowerManager
        return power.isIgnoringBatteryOptimizations(packageName)
    }

    /** Ouvre la demande Android « Ne pas optimiser la batterie » pour EECC TV. */
    @SuppressLint("BatteryLife")
    private fun requestIgnoreBatteryOptimizations(): Boolean {
        if (isIgnoringBatteryOptimizations()) return true
        return try {
            startActivity(
                Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, Uri.parse("package:$packageName")),
            )
            true
        } catch (e: Exception) {
            try {
                startActivity(Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
                true
            } catch (e2: Exception) {
                false
            }
        }
    }

    private companion object {
        const val CHANNEL = "cd.eecc.tv/live_watch"
        const val REQUEST_NOTIFICATIONS = 4201
    }
}
