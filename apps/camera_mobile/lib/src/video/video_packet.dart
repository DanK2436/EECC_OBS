import 'dart:math' as math;
import 'dart:typed_data';

/// Nature d'un paquet vidéo H.264 envoyé à EECC Studio.
enum VideoPacketKind {
  /// Paramètres du flux (SPS/PPS). Nécessaires pour décoder.
  config(1),

  /// Image clé (IDR), décodable seule. Les paramètres sont placés devant.
  keyFrame(2),

  /// Image intermédiaire, qui dépend des précédentes.
  deltaFrame(3),

  /// Son du micro : PCM 16 bits (voir [AudioPayload]), même horloge que les images.
  audioPcm(4);

  const VideoPacketKind(this.code);
  final int code;

  static VideoPacketKind? fromCode(int code) {
    for (final kind in VideoPacketKind.values) {
      if (kind.code == code) return kind;
    }
    return null;
  }
}

/// Paquet vidéo binaire d'EECC Caméra, envoyé sur le WebSocket de la régie.
///
/// En-tête de 12 octets, puis les unités NAL H.264 au format Annex-B :
///
/// | octets | contenu                                                   |
/// |--------|-----------------------------------------------------------|
/// | 0-1    | « EV » (0x45 0x56)                                        |
/// | 2      | version du format : 1                                     |
/// | 3      | nature : 1 paramètres, 2 image clé, 3 image intermédiaire, 4 son PCM |
/// | 4-11   | horodatage en microsecondes, entier non signé gros-boutiste |
///
/// Une image JPEG commence toujours par 0xFF 0xD8 : la régie distingue donc
/// sans ambiguïté l'ancien format (une image JPEG par message) du nouveau.
class VideoPacket {
  static const int magic0 = 0x45; // 'E'
  static const int magic1 = 0x56; // 'V'
  static const int version = 1;
  static const int headerLength = 12;

  final VideoPacketKind kind;
  final int timestampUs;
  final Uint8List payload;

  const VideoPacket(this.kind, this.timestampUs, this.payload);

  /// Le message commence par la signature « EV » (quelle que soit la version).
  static bool hasSignature(List<int> bytes) =>
      bytes.length >= 2 && bytes[0] == magic0 && bytes[1] == magic1;

  static Uint8List encode(VideoPacketKind kind, int timestampUs, List<int> payload) {
    final out = Uint8List(headerLength + payload.length);
    out[0] = magic0;
    out[1] = magic1;
    out[2] = version;
    out[3] = kind.code;
    var value = timestampUs < 0 ? 0 : timestampUs;
    for (var i = 11; i >= 4; i--) {
      out[i] = value & 0xFF;
      value = value >> 8;
    }
    out.setRange(headerLength, out.length, payload);
    return out;
  }

  /// Lit un paquet ; `null` pour un JPEG, un message tronqué ou une version inconnue.
  static VideoPacket? tryParse(Uint8List bytes) {
    if (bytes.length < headerLength || !hasSignature(bytes) || bytes[2] != version) return null;
    final kind = VideoPacketKind.fromCode(bytes[3]);
    if (kind == null) return null;
    var timestamp = 0;
    for (var i = 4; i < 12; i++) {
      timestamp = (timestamp << 8) | bytes[i];
    }
    return VideoPacket(kind, timestamp, Uint8List.sublistView(bytes, headerLength));
  }
}

/// Outils sur un flux H.264 Annex-B (unités NAL séparées par 00 00 01 ou 00 00 00 01).
class AnnexB {
  static const int nalSlice = 1;
  static const int nalIdr = 5;
  static const int nalSei = 6;
  static const int nalSps = 7;
  static const int nalPps = 8;
  static const int nalAccessUnitDelimiter = 9;

  /// Types des unités NAL, dans l'ordre du flux.
  static List<int> nalTypes(List<int> data) {
    final types = <int>[];
    var i = 0;
    while (i + 3 < data.length) {
      if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1) {
        types.add(data[i + 3] & 0x1F);
        i += 3;
      } else {
        i++;
      }
    }
    return types;
  }

  static bool contains(List<int> data, int nalType) => nalTypes(data).contains(nalType);

  /// Le flux commence par un code de début (00 00 01 ou 00 00 00 01).
  static bool startsWithStartCode(List<int> data) {
    if (data.length >= 3 && data[0] == 0 && data[1] == 0 && data[2] == 1) return true;
    return data.length >= 4 && data[0] == 0 && data[1] == 0 && data[2] == 0 && data[3] == 1;
  }
}

/// Transforme les sorties brutes de l'encodeur Android en paquets pour la régie.
///
/// Les encodeurs Android ne donnent les paramètres (SPS/PPS) qu'une fois, au
/// démarrage. On les garde et on les replace devant chaque image clé : la régie
/// peut ainsi (re)démarrer son décodeur sur n'importe quelle image clé.
class H264PacketAssembler {
  Uint8List? _config;

  Uint8List? get config => _config;

  void reset() => _config = null;

  /// `kindCode` : 1 paramètres, 2 image clé, 3 image intermédiaire (codes de l'encodeur).
  Uint8List? build(int kindCode, int timestampUs, Uint8List data) {
    final kind = VideoPacketKind.fromCode(kindCode);
    if (kind == null || data.isEmpty) return null;
    switch (kind) {
      case VideoPacketKind.config:
        _config = Uint8List.fromList(data);
        return VideoPacket.encode(kind, timestampUs, data);
      case VideoPacketKind.keyFrame:
        final config = _config;
        if (config != null && !AnnexB.contains(data, AnnexB.nalSps)) {
          final joined = Uint8List(config.length + data.length)
            ..setRange(0, config.length, config)
            ..setRange(config.length, config.length + data.length, data);
          return VideoPacket.encode(kind, timestampUs, joined);
        }
        return VideoPacket.encode(kind, timestampUs, data);
      case VideoPacketKind.deltaFrame:
        return VideoPacket.encode(kind, timestampUs, data);
      case VideoPacketKind.audioPcm:
        return null; // le son passe par AudioPayload, pas par l'encodeur vidéo
    }
  }
}

/// Contenu d'un paquet son ([VideoPacketKind.audioPcm]) :
/// fréquence d'échantillonnage (4 octets, gros-boutiste), nombre de voies (1 octet),
/// puis les échantillons PCM 16 bits petit-boutistes, entrelacés si stéréo.
class AudioPayload {
  static const int headerLength = 5;

  /// Valeur de la négociation : téléphone `audio_codecs`, régie `audio_transport`.
  static const String codec = 'pcm_s16le';

  final int sampleRate;
  final int channels;
  final Uint8List pcm;

  const AudioPayload(this.sampleRate, this.channels, this.pcm);

  static Uint8List encode(int sampleRate, int channels, List<int> pcm) {
    final out = Uint8List(headerLength + pcm.length);
    out[0] = (sampleRate >> 24) & 0xFF;
    out[1] = (sampleRate >> 16) & 0xFF;
    out[2] = (sampleRate >> 8) & 0xFF;
    out[3] = sampleRate & 0xFF;
    out[4] = channels;
    out.setRange(headerLength, out.length, pcm);
    return out;
  }

  static AudioPayload? tryParse(Uint8List payload) {
    if (payload.length < headerLength) return null;
    final rate = (payload[0] << 24) | (payload[1] << 16) | (payload[2] << 8) | payload[3];
    final channels = payload[4];
    if (rate < 8000 || rate > 96000 || channels < 1 || channels > 2) return null;
    if ((payload.length - headerLength) % (2 * channels) != 0) return null;
    return AudioPayload(rate, channels, Uint8List.sublistView(payload, headerLength));
  }

  /// Paquet complet prêt à partir sur le WebSocket.
  static Uint8List packet(int timestampUs, int sampleRate, int channels, List<int> pcm) =>
      VideoPacket.encode(VideoPacketKind.audioPcm, timestampUs, encode(sampleRate, channels, pcm));
}

/// Réglages de l'encodeur H.264 du téléphone.
class H264Settings {
  static const int minBitrate = 4000000;
  static const int maxBitrate = 8000000;

  /// Environ 0,1 bit par pixel et par image, borné entre 4 et 8 Mbit/s :
  /// 720p30 → 4 Mbit/s, 1080p30 → 6,2 Mbit/s, 4K → 8 Mbit/s.
  static int bitrateFor(int width, int height, int fps) {
    final raw = (width * height * math.max(fps, 1) * 0.1).round();
    return raw.clamp(minBitrate, maxBitrate).toInt();
  }
}

/// Cadence d'envoi régulière.
///
/// L'ancien calcul (« au moins 1000/fps ms depuis la dernière image ») jetait une
/// image sur deux quand la caméra livrait 30 i/s avec un peu de gigue : 25 i/s
/// demandées donnaient en réalité 15 i/s, d'où un flux saccadé.
/// Ici on suit un échéancier, avec une tolérance d'un quart d'intervalle.
class FramePacer {
  FramePacer(this.fps);

  int fps;
  int _nextDueUs = -1;

  void reset() => _nextDueUs = -1;

  bool shouldSend(int nowUs) {
    final interval = 1000000 ~/ math.max(fps, 1);
    if (_nextDueUs >= 0 && nowUs + interval ~/ 4 < _nextDueUs) return false;
    if (_nextDueUs < 0 || nowUs - _nextDueUs > interval) {
      // Premier envoi ou longue pause : on repart de maintenant, sans rattrapage en rafale.
      _nextDueUs = nowUs + interval;
    } else {
      _nextDueUs += interval;
    }
    return true;
  }
}
