import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import 'package:eecc_camera/src/models/session_config.dart';
import 'package:eecc_camera/src/services/studio_connection_service.dart';
import 'package:eecc_camera/src/video/video_packet.dart';
import 'package:flutter_test/flutter_test.dart';

/// Négociation du transport vidéo avec une régie simulée (WebSocket local).
/// Ne remplace pas un essai avec un vrai téléphone et EECC Studio.
void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  test('le téléphone annonce h264, suit le choix de la régie et ses demandes', () async {
    final studio = await _VideoStudio.start(transport: 'h264');
    final transports = <String>[];
    var keyFrameRequests = 0;
    final service = _service(
      studio.port,
      onTransport: transports.add,
      onKeyFrame: () => keyFrameRequests++,
    )..videoCodecs = const ['h264', 'jpeg'];

    await service.connect();
    await _until(() => service.isConnected);
    expect(studio.announcedCodecs, ['h264', 'jpeg']);
    expect(service.videoTransport, 'h264');
    expect(transports, ['h264']);

    // Les paquets H.264 partent en binaire avec la signature « EV ».
    service.sendVideoFrame(
      VideoPacket.encode(VideoPacketKind.config, 0, [0, 0, 0, 1, 0x67]),
      countsAsFrame: false,
    );
    service.sendVideoFrame(VideoPacket.encode(VideoPacketKind.keyFrame, 33333, [0, 0, 0, 1, 0x65]));
    await _until(() => studio.binary.length == 2);
    expect(VideoPacket.tryParse(studio.binary[0])!.kind, VideoPacketKind.config);
    final key = VideoPacket.tryParse(studio.binary[1])!;
    expect(key.kind, VideoPacketKind.keyFrame);
    expect(key.timestampUs, 33333);

    studio.send({'type': 'key_frame_request'});
    await _until(() => keyFrameRequests == 1);

    // La régie ne peut plus décoder : retour au JPEG.
    studio.send({'type': 'video_transport', 'transport': 'jpeg', 'message': 'ffmpeg absent'});
    await _until(() => service.videoTransport == 'jpeg');
    expect(transports, ['h264', 'jpeg']);

    service.disconnect();
    await studio.close();
  });

  test('une régie ancienne, qui ne parle pas de vidéo, garde le JPEG', () async {
    final studio = await _VideoStudio.start(transport: null);
    final service = _service(studio.port)..videoCodecs = const ['h264', 'jpeg'];
    await service.connect();
    await _until(() => service.isConnected);
    expect(service.videoTransport, 'jpeg');

    // L'image JPEG part comme avant, sans en-tête.
    final jpeg = Uint8List.fromList([0xFF, 0xD8, 0x01, 0x02, 0xFF, 0xD9]);
    service.sendVideoFrame(jpeg);
    await _until(() => studio.binary.isNotEmpty);
    expect(studio.binary.single, jpeg);

    service.disconnect();
    await studio.close();
  });

  test('le son du micro part seulement si la régie l\'accepte', () async {
    final studio = await _VideoStudio.start(transport: 'h264', audioTransport: AudioPayload.codec);
    final service = _service(studio.port)
      ..videoCodecs = const ['h264', 'jpeg']
      ..audioCodecs = const [AudioPayload.codec];
    await service.connect();
    await _until(() => service.isConnected);
    expect(studio.announcedAudioCodecs, [AudioPayload.codec]);
    expect(service.audioAccepted, isTrue);

    service.sendAudio(AudioPayload.packet(20000, 48000, 1, List<int>.filled(1920, 0)));
    await _until(() => studio.binary.isNotEmpty);
    final packet = VideoPacket.tryParse(studio.binary.single)!;
    expect(packet.kind, VideoPacketKind.audioPcm);
    expect(packet.timestampUs, 20000);
    expect(AudioPayload.tryParse(packet.payload)!.pcm.length, 1920);

    service.disconnect();
    await studio.close();

    // Régie ancienne : aucun paquet son (elle le prendrait pour une image).
    final old = await _VideoStudio.start(transport: null);
    final oldService = _service(old.port)..audioCodecs = const [AudioPayload.codec];
    await oldService.connect();
    await _until(() => oldService.isConnected);
    expect(oldService.audioAccepted, isFalse);
    oldService.sendAudio(AudioPayload.packet(0, 48000, 1, [0, 0]));
    await Future<void>.delayed(const Duration(milliseconds: 200));
    expect(old.binary, isEmpty);

    oldService.disconnect();
    await old.close();
  });

  test('un téléphone sans encodeur H.264 reste en JPEG même si la régie le propose', () async {
    final studio = await _VideoStudio.start(transport: 'h264');
    final service = _service(studio.port);
    await service.connect();
    await _until(() => service.isConnected);
    expect(studio.announcedCodecs, ['jpeg']);
    expect(service.videoTransport, 'jpeg');

    // Une demande de passage en H.264 n'a pas d'effet sans encodeur.
    studio.send({'type': 'video_transport', 'transport': 'h264'});
    await Future<void>.delayed(const Duration(milliseconds: 200));
    expect(service.videoTransport, 'jpeg');

    service.disconnect();
    await studio.close();
  });
}

StudioConnectionService _service(
  int port, {
  void Function(String transport)? onTransport,
  void Function()? onKeyFrame,
}) {
  return StudioConnectionService(
    config: StudioSessionConfig(
      studioIp: '127.0.0.1',
      port: port,
      token: 'abcdefghijklmnopqrstuv',
      studioName: 'EECC Studio',
      displayName: 'Téléphone H.264',
      expiresAt: DateTime.utc(2099),
    ),
    onTallyChanged: (_) {},
    onConnectionStatusChanged: (_) {},
    onVideoTransportChanged: onTransport,
    onKeyFrameRequested: onKeyFrame,
    handshakeTimeout: const Duration(seconds: 2),
  );
}

Future<void> _until(bool Function() ready) async {
  final deadline = DateTime.now().add(const Duration(seconds: 10));
  while (DateTime.now().isBefore(deadline)) {
    if (ready()) return;
    await Future<void>.delayed(const Duration(milliseconds: 20));
  }
  fail('état attendu non atteint');
}

/// Régie simulée : répond au handshake et note ce que le téléphone envoie.
class _VideoStudio {
  _VideoStudio(this._server);

  final HttpServer _server;
  WebSocket? _socket;
  int port = 0;
  List<String>? announcedCodecs;
  List<String>? announcedAudioCodecs;
  final List<Uint8List> binary = [];

  static Future<_VideoStudio> start({required String? transport, String? audioTransport}) async {
    final http = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    final studio = _VideoStudio(http)..port = http.port;
    http.listen((request) async {
      if (!WebSocketTransformer.isUpgradeRequest(request)) {
        request.response.statusCode = 404;
        await request.response.close();
        return;
      }
      final socket = await WebSocketTransformer.upgrade(request);
      studio._socket = socket;
      socket.listen((raw) {
        if (raw is List<int>) {
          studio.binary.add(Uint8List.fromList(raw));
          return;
        }
        final message = jsonDecode(raw as String) as Map<String, dynamic>;
        if (message['type'] != 'handshake') return;
        final codecs = message['video_codecs'];
        studio.announcedCodecs = codecs is List ? codecs.map((value) => '$value').toList() : null;
        final audioCodecs = message['audio_codecs'];
        studio.announcedAudioCodecs = audioCodecs is List ? audioCodecs.map((value) => '$value').toList() : null;
        socket.add(jsonEncode({
          'type': 'handshake_ack',
          'session_id': 'session-video',
          'assigned_slot': 'Cam-2',
          'slot_number': 2,
          'studio_name': 'EECC Studio',
          if (transport != null) 'video_transport': transport,
          if (audioTransport != null) 'audio_transport': audioTransport,
        }));
      });
    });
    return studio;
  }

  void send(Map<String, dynamic> message) => _socket?.add(jsonEncode(message));

  Future<void> close() => _server.close(force: true);
}
