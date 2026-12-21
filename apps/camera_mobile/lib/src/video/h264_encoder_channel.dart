import 'dart:async';
import 'dart:typed_data';

import 'package:camera/camera.dart';
import 'package:flutter/services.dart';

/// Sortie de l'encodeur : unités NAL Annex-B d'une image (ou les paramètres SPS/PPS).
class EncodedVideoChunk {
  /// 1 paramètres, 2 image clé, 3 image intermédiaire (voir `VideoPacketKind`).
  final int kind;
  final int timestampUs;
  final Uint8List data;

  const EncodedVideoChunk(this.kind, this.timestampUs, this.data);
}

/// Pont vers l'encodeur H.264 matériel d'Android (MediaCodec, côté Kotlin).
class H264EncoderChannel {
  static const MethodChannel _method = MethodChannel('cd.eecc.camera/h264');
  static const EventChannel _events = EventChannel('cd.eecc.camera/h264/packets');

  StreamSubscription<dynamic>? _subscription;
  int _generation = 0;

  /// Un encodeur H.264 utilisable existe sur ce téléphone (Android 6 ou plus).
  static Future<bool> isSupported() async {
    try {
      return await _method.invokeMethod<bool>('isSupported') ?? false;
    } catch (_) {
      return false;
    }
  }

  bool get isRunning => _generation > 0;

  void listen({
    required void Function(EncodedVideoChunk chunk) onChunk,
    required void Function(String message) onError,
  }) {
    _subscription ??= _events.receiveBroadcastStream().listen(
      (dynamic event) {
        if (event is! Map) return;
        final generation = event['gen'];
        // Sorties d'un encodeur déjà arrêté (changement de taille, reconnexion) : ignorées.
        if (generation is! int || generation != _generation || _generation == 0) return;
        final error = event['error'];
        if (error is String) {
          onError(error);
          return;
        }
        final kind = event['kind'];
        final timestamp = event['ptsUs'];
        final data = event['data'];
        if (kind is int && timestamp is num && data is Uint8List) {
          onChunk(EncodedVideoChunk(kind, timestamp.toInt(), data));
        }
      },
      onError: (Object error) => onError('$error'),
    );
  }

  Future<bool> start({
    required int width,
    required int height,
    required int fps,
    required int bitrate,
  }) async {
    try {
      final generation = await _method.invokeMethod<int>('start', {
        'width': width,
        'height': height,
        'fps': fps,
        'bitrate': bitrate,
      });
      _generation = generation ?? 0;
    } catch (_) {
      _generation = 0;
    }
    return _generation > 0;
  }

  /// Confie une image YUV 4:2:0 du capteur à l'encodeur. Retourne `false` s'il est arrêté.
  /// L'horodatage est posé côté Android, avec la même horloge que le micro.
  Future<bool> encode(CameraImage image) async {
    if (_generation == 0 || image.planes.length < 3) return false;
    final y = image.planes[0];
    final u = image.planes[1];
    final v = image.planes[2];
    try {
      return await _method.invokeMethod<bool>('encode', {
            'y': y.bytes,
            'u': u.bytes,
            'v': v.bytes,
            'width': image.width,
            'height': image.height,
            'yRowStride': y.bytesPerRow,
            'uRowStride': u.bytesPerRow,
            'uPixelStride': u.bytesPerPixel ?? 1,
            'vRowStride': v.bytesPerRow,
            'vPixelStride': v.bytesPerPixel ?? 1,
          }) ??
          false;
    } catch (_) {
      return false;
    }
  }

  Future<void> requestKeyFrame() async {
    if (_generation == 0) return;
    try {
      await _method.invokeMethod<void>('requestKeyFrame');
    } catch (_) {}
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
