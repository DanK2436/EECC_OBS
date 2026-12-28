import 'dart:async';
import 'dart:typed_data';

import 'package:flutter/services.dart';

/// Bloc de son capté par le micro (PCM 16 bits petit-boutiste, mono, 48 kHz).
class MicrophoneChunk {
  final int timestampUs;
  final Uint8List pcm;

  /// Niveau du bloc pour le vumètre : 0 (-60 dBFS ou moins) à 1 (0 dBFS).
  final double level;

  const MicrophoneChunk(this.timestampUs, this.pcm, this.level);
}

/// Pont vers le micro Android (AudioRecord, côté Kotlin).
class PhoneMicrophoneChannel {
  static const int sampleRate = 48000;
  static const int channels = 1;

  static const MethodChannel _method = MethodChannel('cd.eecc.camera/audio');
  static const EventChannel _events = EventChannel('cd.eecc.camera/audio/packets');

  StreamSubscription<dynamic>? _subscription;
  int _generation = 0;

  bool get isRunning => _generation > 0;

  void listen({
    required void Function(MicrophoneChunk chunk) onChunk,
    required void Function(String message) onError,
  }) {
    _subscription ??= _events.receiveBroadcastStream().listen(
      (dynamic event) {
        if (event is! Map) return;
        final generation = event['gen'];
        // Blocs d'une capture déjà arrêtée (micro coupé, déconnexion) : ignorés.
        if (generation is! int || generation != _generation || _generation == 0) return;
        final error = event['error'];
        if (error is String) {
          _generation = 0;
          onError(error);
          return;
        }
        final timestamp = event['ptsUs'];
        final data = event['data'];
        final level = event['level'];
        if (timestamp is num && data is Uint8List) {
          onChunk(MicrophoneChunk(timestamp.toInt(), data, level is num ? level.toDouble() : 0));
        }
      },
      onError: (Object error) => onError('$error'),
    );
  }

  /// Ouvre le micro (et demande l'autorisation la première fois). Retourne `false` s'il reste fermé.
  Future<bool> start() async {
    try {
      final generation = await _method.invokeMethod<int>('start');
      _generation = generation ?? 0;
    } catch (_) {
      _generation = 0;
    }
    return _generation > 0;
  }

  Future<void> stop() async {
    _generation = 0;
    try {
      await _method.invokeMethod<void>('stop');
    } catch (_) {}
  }

  Future<void> dispose() async {
    await stop();
    await _subscription?.cancel();
    _subscription = null;
  }
}
