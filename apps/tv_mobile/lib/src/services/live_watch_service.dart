import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';

import '../constants/config.dart';

/// Résultat d'un changement de l'interrupteur « Notifications de culte ».
enum LiveWatchResult { enabled, disabled, permissionDenied, unavailable }

/// Veille des directs (sans Firebase).
///
/// Un service Android toujours actif (android/.../LiveWatchService.kt) écoute
/// la table Supabase `live_feed` en temps réel et affiche des notifications :
/// « Le culte commence en direct », puis les nouveaux messages et images
/// pendant le direct. Cette classe est le pont entre l'application et ce service.
class LiveWatchService {
  LiveWatchService._();
  static final LiveWatchService instance = LiveWatchService._();

  static const MethodChannel _channel = MethodChannel('cd.eecc.tv/live_watch');

  /// Passe à vrai quand un appui sur une notification demande l'onglet Direct.
  /// Les onglets (MainNavigationShell) l'écoutent et le remettent à faux.
  final ValueNotifier<bool> openLiveRequest = ValueNotifier<bool>(false);

  bool _savedChoiceApplied = false;

  /// Seul Android a le service de veille.
  bool get isSupported => !kIsWeb && defaultTargetPlatform == TargetPlatform.android;

  /// À appeler une fois au démarrage, avant runApp. Ne lève jamais d'erreur.
  Future<void> initialize() async {
    if (!isSupported) return;
    _channel.setMethodCallHandler((call) async {
      if (call.method == 'openLive') openLiveRequest.value = true;
      return null;
    });
    try {
      // Application ouverte par un appui sur une notification du direct.
      final route = await _channel.invokeMethod<String>('consumeLaunchRoute');
      if (route == 'live') openLiveRequest.value = true;
    } catch (e) {
      debugPrint('Veille des directs indisponible : $e');
    }
  }

  /// Choix mémorisé par Android (activé par défaut).
  Future<bool> isEnabled() async {
    if (!isSupported) return false;
    try {
      return await _channel.invokeMethod<bool>('isEnabled') ?? true;
    } catch (_) {
      return true;
    }
  }

  /// Au premier affichage des onglets : demande l'autorisation (Android 13+)
  /// puis démarre la veille si l'utilisateur ne l'a pas coupée.
  Future<void> applySavedChoice() async {
    if (!isSupported || _savedChoiceApplied) return;
    _savedChoiceApplied = true;
    if (!await isEnabled()) return;
    await _requestPermission();
    await _start();
  }

  /// Appelé par l'interrupteur du profil. Le choix est gardé par Android.
  Future<LiveWatchResult> setEnabled(bool enabled) async {
    if (!isSupported) return LiveWatchResult.unavailable;
    try {
      if (!enabled) {
        await _channel.invokeMethod<bool>('stop');
        return LiveWatchResult.disabled;
      }
      final allowed = await _requestPermission();
      final started = await _start();
      if (!started) return LiveWatchResult.unavailable;
      return allowed ? LiveWatchResult.enabled : LiveWatchResult.permissionDenied;
    } catch (e) {
      debugPrint('Veille des directs : $e');
      return LiveWatchResult.unavailable;
    }
  }

  /// Vrai si Android n'applique pas l'optimisation de batterie à EECC TV.
  Future<bool> isBatteryOptimizationIgnored() async {
    if (!isSupported) return true;
    try {
      return await _channel.invokeMethod<bool>('isIgnoringBatteryOptimizations') ?? false;
    } catch (_) {
      return false;
    }
  }

  /// Ouvre la demande Android « Ne pas optimiser la batterie » pour EECC TV.
  Future<void> requestBatteryExclusion() async {
    if (!isSupported) return;
    try {
      await _channel.invokeMethod<bool>('requestIgnoreBatteryOptimizations');
    } catch (e) {
      debugPrint('Réglage de batterie impossible à ouvrir : $e');
    }
  }

  Future<bool> _requestPermission() async {
    try {
      return await _channel.invokeMethod<bool>('requestNotificationPermission') ?? false;
    } catch (_) {
      return false;
    }
  }

  Future<bool> _start() async {
    try {
      return await _channel.invokeMethod<bool>('start', <String, String>{
            'url': EeccConfig.supabaseUrl,
            'key': EeccConfig.supabaseAnonKey,
          }) ??
          false;
    } catch (e) {
      debugPrint('Démarrage de la veille impossible : $e');
      return false;
    }
  }
}
