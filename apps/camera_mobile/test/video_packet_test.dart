import 'dart:typed_data';

import 'package:eecc_camera/src/video/video_packet.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  // Vecteur partagé avec apps/studio_native/tests/EeccStudio.Core.Tests/CameraVideoTransportTests.cs :
  // le téléphone et la régie doivent produire et lire exactement ces octets.
  final sharedVector = Uint8List.fromList([
    0x45, 0x56, 0x01, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0F, 0x42, 0x40, //
    0x00, 0x00, 0x01, 0x41, 0x9A,
  ]);

  group('VideoPacket', () {
    test('en-tête de 12 octets, horodatage gros-boutiste, aller-retour', () {
      final payload = Uint8List.fromList([0, 0, 0, 1, 0x65, 0xAA, 0xBB]);
      final data = VideoPacket.encode(VideoPacketKind.keyFrame, 0x0102030405060708, payload);

      expect(data.length, VideoPacket.headerLength + payload.length);
      expect(data.sublist(0, 12), [0x45, 0x56, 0x01, 0x02, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);
      expect(VideoPacket.hasSignature(data), isTrue);

      final packet = VideoPacket.tryParse(data)!;
      expect(packet.kind, VideoPacketKind.keyFrame);
      expect(packet.timestampUs, 0x0102030405060708);
      expect(packet.payload, payload);
    });

    test('vecteur commun avec la régie', () {
      final payload = [0x00, 0x00, 0x01, 0x41, 0x9A];
      expect(VideoPacket.encode(VideoPacketKind.deltaFrame, 1000000, payload), sharedVector);

      final packet = VideoPacket.tryParse(sharedVector)!;
      expect(packet.kind, VideoPacketKind.deltaFrame);
      expect(packet.timestampUs, 1000000);
      expect(packet.payload, payload);
    });

    test('un JPEG ou un message abîmé n\'est pas un paquet vidéo', () {
      final jpeg = Uint8List.fromList([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01]);
      expect(VideoPacket.hasSignature(jpeg), isFalse);
      expect(VideoPacket.tryParse(jpeg), isNull);

      expect(VideoPacket.tryParse(Uint8List.sublistView(sharedVector, 0, 11)), isNull);

      final futureVersion = Uint8List.fromList(sharedVector)..[2] = 2;
      expect(VideoPacket.hasSignature(futureVersion), isTrue);
      expect(VideoPacket.tryParse(futureVersion), isNull);

      final unknownKind = Uint8List.fromList(sharedVector)..[3] = 9;
      expect(VideoPacket.tryParse(unknownKind), isNull);

      final headerOnly = VideoPacket.tryParse(Uint8List.sublistView(sharedVector, 0, 12))!;
      expect(headerOnly.payload, isEmpty);
    });

    test('un horodatage négatif est ramené à zéro', () {
      final data = VideoPacket.encode(VideoPacketKind.config, -5, [0, 0, 1, 0x67]);
      expect(VideoPacket.tryParse(data)!.timestampUs, 0);
    });
  });

  group('AnnexB', () {
    test('types des unités NAL avec codes de début de 3 et 4 octets', () {
      final stream = [
        0x00, 0x00, 0x00, 0x01, 0x67, 0x42, 0x00, 0x1F, // SPS
        0x00, 0x00, 0x00, 0x01, 0x68, 0xCE, 0x3C, 0x80, // PPS
        0x00, 0x00, 0x01, 0x65, 0x88, 0x84, 0x00, // IDR
      ];
      expect(AnnexB.nalTypes(stream), [7, 8, 5]);
      expect(AnnexB.contains(stream, AnnexB.nalSps), isTrue);
      expect(AnnexB.contains(stream, AnnexB.nalSlice), isFalse);
      expect(AnnexB.nalTypes([0xFF, 0xD8, 0x00, 0x00]), isEmpty);
      expect(AnnexB.startsWithStartCode(stream), isTrue);
      expect(AnnexB.startsWithStartCode([0x00, 0x00, 0x01, 0x41]), isTrue);
      expect(AnnexB.startsWithStartCode([0xFF, 0xD8]), isFalse);
    });
  });

  group('H264PacketAssembler', () {
    final config = Uint8List.fromList([0, 0, 0, 1, 0x67, 0x42, 0, 0, 0, 1, 0x68, 0xCE]);
    final idr = Uint8List.fromList([0, 0, 0, 1, 0x65, 0x88]);
    final slice = Uint8List.fromList([0, 0, 0, 1, 0x41, 0x9A]);

    test('les paramètres sont envoyés puis replacés devant chaque image clé', () {
      final assembler = H264PacketAssembler();

      final configPacket = VideoPacket.tryParse(assembler.build(1, 10, config)!)!;
      expect(configPacket.kind, VideoPacketKind.config);
      expect(configPacket.payload, config);
      expect(assembler.config, config);

      final keyPacket = VideoPacket.tryParse(assembler.build(2, 20, idr)!)!;
      expect(keyPacket.kind, VideoPacketKind.keyFrame);
      expect(keyPacket.timestampUs, 20);
      expect(keyPacket.payload, [...config, ...idr]);
      expect(AnnexB.nalTypes(keyPacket.payload), [7, 8, 5]);

      final deltaPacket = VideoPacket.tryParse(assembler.build(3, 53, slice)!)!;
      expect(deltaPacket.kind, VideoPacketKind.deltaFrame);
      expect(deltaPacket.payload, slice);
    });

    test('une image clé qui porte déjà ses paramètres n\'est pas doublée', () {
      final assembler = H264PacketAssembler()..build(1, 0, config);
      final withParameters = Uint8List.fromList([...config, ...idr]);
      final keyPacket = VideoPacket.tryParse(assembler.build(2, 0, withParameters)!)!;
      expect(keyPacket.payload, withParameters);
    });

    test('sans paramètres connus, l\'image clé part telle quelle ; un code inconnu est écarté', () {
      final assembler = H264PacketAssembler();
      expect(VideoPacket.tryParse(assembler.build(2, 0, idr)!)!.payload, idr);
      expect(assembler.build(7, 0, idr), isNull);
      expect(assembler.build(3, 0, Uint8List(0)), isNull);

      assembler.build(1, 0, config);
      assembler.reset();
      expect(assembler.config, isNull);
    });
  });

  group('AudioPayload', () {
    // Vecteur partagé avec CameraVideoTransportTests.cs (Audio_SharedVector_MatchesThePhoneFormat).
    final audioVector = Uint8List.fromList([
      0x45, 0x56, 0x01, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0F, 0x42, 0x40, //
      0x00, 0x00, 0xBB, 0x80, 0x01, //
      0x00, 0x00, 0xFF, 0x7F, 0x01, 0x80, 0xFF, 0xFF,
    ]);
    final pcm = [0x00, 0x00, 0xFF, 0x7F, 0x01, 0x80, 0xFF, 0xFF];

    test('paquet son : 48 kHz mono, même en-tête que la vidéo', () {
      expect(AudioPayload.packet(1000000, 48000, 1, pcm), audioVector);

      final packet = VideoPacket.tryParse(audioVector)!;
      expect(packet.kind, VideoPacketKind.audioPcm);
      expect(packet.timestampUs, 1000000);
      final audio = AudioPayload.tryParse(packet.payload)!;
      expect(audio.sampleRate, 48000);
      expect(audio.channels, 1);
      expect(audio.pcm, pcm);
    });

    test('un contenu son incohérent est refusé', () {
      expect(AudioPayload.tryParse(Uint8List.fromList([0, 0, 0xBB])), isNull);
      // 7 octets de PCM : pas un nombre entier d'échantillons 16 bits.
      expect(AudioPayload.tryParse(AudioPayload.encode(48000, 1, [1, 2, 3, 4, 5, 6, 7])), isNull);
      expect(AudioPayload.tryParse(AudioPayload.encode(48000, 3, [0, 0, 0, 0, 0, 0])), isNull);
      expect(AudioPayload.tryParse(AudioPayload.encode(1000, 1, [0, 0])), isNull);
      expect(AudioPayload.tryParse(AudioPayload.encode(44100, 2, [0, 0, 0, 0]))!.channels, 2);
    });

    test('l\'assembleur vidéo n\'émet jamais de paquet son', () {
      expect(H264PacketAssembler().build(VideoPacketKind.audioPcm.code, 0, Uint8List.fromList(pcm)), isNull);
    });
  });

  group('H264Settings', () {
    test('débit entre 4 et 8 Mbit/s selon la définition', () {
      expect(H264Settings.bitrateFor(1280, 720, 30), 4000000);
      expect(H264Settings.bitrateFor(1920, 1080, 30), 6220800);
      expect(H264Settings.bitrateFor(3840, 2160, 30), 8000000);
      expect(H264Settings.bitrateFor(640, 480, 15), 4000000);
    });
  });

  group('FramePacer', () {
    /// Images d'une caméra à 30 i/s avec une gigue de ±3 ms, sur [seconds] secondes.
    List<int> camera30(int seconds) {
      final times = <int>[];
      for (var i = 0; i < 30 * seconds; i++) {
        final jitter = (i % 3 - 1) * 3000;
        times.add(i * 33333 + jitter + 5000);
      }
      return times;
    }

    int sentOver(FramePacer pacer, List<int> times) => times.where(pacer.shouldSend).length;

    test('30 i/s demandées sur une caméra à 30 i/s : aucune image perdue', () {
      expect(sentOver(FramePacer(30), camera30(10)), 300);
    });

    test('25 i/s demandées : environ 25 images par seconde, pas 15', () {
      final sent = sentOver(FramePacer(25), camera30(10));
      expect(sent, inInclusiveRange(245, 255));
    });

    test('15 i/s demandées : une image sur deux', () {
      final sent = sentOver(FramePacer(15), camera30(10));
      expect(sent, inInclusiveRange(148, 152));
    });

    test('après une pause, pas de rafale de rattrapage', () {
      final pacer = FramePacer(30);
      expect(pacer.shouldSend(0), isTrue);
      expect(pacer.shouldSend(5000000), isTrue);
      expect(pacer.shouldSend(5010000), isFalse);
      expect(pacer.shouldSend(5033000), isTrue);
    });
  });
}
