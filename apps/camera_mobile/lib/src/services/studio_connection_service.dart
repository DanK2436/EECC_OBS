import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:math';

import 'package:battery_plus/battery_plus.dart';
import 'package:web_socket_channel/io.dart';

import '../models/device_telemetry.dart';
import '../models/session_config.dart';
import '../pairing/reconnect_policy.dart';
import '../pairing/studio_link_phase.dart';
import '../video/video_packet.dart';

/// Liaison WebSocket réelle avec EECC Studio.
/// L'état connecté n'est posé qu'après un handshake_ack de la régie.
class StudioConnectionService {
  final StudioSessionConfig config;
  final void Function(TallyState tally) onTallyChanged;
  final void Function(bool isConnected) onConnectionStatusChanged;
  final void Function(String command, dynamic payload)? onRemoteCommandReceived;
  final void Function(String assignedSlot, int slotNumber)? onSlotAssigned;
  final void Function(int realFps, int realBitrateKbps)? onMetricsUpdated;
  final void Function(String code, String message)? onRejected;
  final void Function(String message)? onStatus;
  final void Function(StudioLinkPhase phase)? onPhaseChanged;
  final void Function(String sdp, String codec, int fps, String resolution)? onWebRtcOfferReceived;
  final void Function(String sdp)? onWebRtcAnswerReceived;
  final void Function(String candidate, String? sdpMid, int sdpMLineIndex)? onIceCandidateReceived;
  final void Function(bool ready)? onWebRtcReadyReceived;

  /// La régie a choisi (ou changé) le transport vidéo : `h264` ou `jpeg`.
  final void Function(String transport)? onVideoTransportChanged;

  /// La régie a besoin d'une image clé (décodeur qui démarre ou qui a pris du retard).
  final void Function()? onKeyFrameRequested;
  final Duration handshakeTimeout;

  final Battery _battery = Battery();
  final String _deviceId = 'phone-${Random.secure().nextInt(1 << 32)}';
  IOWebSocketChannel? _wsChannel;
  StreamSubscription? _wsSubscription;
  Timer? _telemetryTimer;
  Timer? _heartbeatTimer;
  Timer? _handshakeTimeoutTimer;
  Timer? _retryTimer;

  bool _isConnected = false;
  StudioLinkPhase _phase = StudioLinkPhase.disconnected;
  bool _userLeft = false;
  int _retry = 0;
  int _generation = 0;
  String? _sessionId;
  String? _lastRejectCode;
  TallyState _currentTally = TallyState.standby;
  String _assignedSlot = '';
  int _slotNumber = 0;

  int _lastBatteryLevel = -1;
  bool _isCharging = false;
  double _currentAudioLevel = 0.0;
  int _framesSentThisSecond = 0;
  int _bytesSentThisSecond = 0;
  int _currentRealFps = 0;
  int _currentRealBitrateKbps = 0;
  DateTime _lastRateCalculation = DateTime.now();

  /// Formats vidéo que ce téléphone sait produire, annoncés à la régie à la connexion.
  /// `h264` n'est ajouté que si l'encodeur matériel est disponible.
  List<String> videoCodecs = const ['jpeg'];
  String _videoTransport = 'jpeg';
  String _lastSentCodec = 'JPEG';

  /// Formats de son que ce téléphone sait envoyer (`pcm_s16le` si le micro est utilisable).
  List<String> audioCodecs = const [];
  bool _audioAccepted = false;

  StudioConnectionService({
    required this.config,
    required this.onTallyChanged,
    required this.onConnectionStatusChanged,
    this.onRemoteCommandReceived,
    this.onSlotAssigned,
    this.onMetricsUpdated,
    this.onRejected,
    this.onStatus,
    this.onPhaseChanged,
    this.onWebRtcOfferReceived,
    this.onWebRtcAnswerReceived,
    this.onIceCandidateReceived,
    this.onWebRtcReadyReceived,
    this.onVideoTransportChanged,
    this.onKeyFrameRequested,
    this.handshakeTimeout = const Duration(seconds: 8),
  });

  bool get isConnected => _isConnected;
  StudioLinkPhase get phase => _phase;
  bool get canReconnect => _sessionId != null && !_userLeft;
  String? get sessionId => _sessionId;
  TallyState get currentTally => _currentTally;
  String get assignedSlot => _assignedSlot;
  int get slotNumber => _slotNumber;
  String get deviceId => _deviceId;
  int get realFps => _currentRealFps;
  int get realBitrateKbps => _currentRealBitrateKbps;

  /// Transport accepté par la régie : `h264` (flux continu) ou `jpeg` (une image par message).
  String get videoTransport => _videoTransport;

  /// La régie a accepté le son du micro (une régie ancienne ne sait pas le lire).
  bool get audioAccepted => _audioAccepted;
  String currentResolution = '16K Ultra-HD';

  void setResolution(String res) {
    currentResolution = res;
  }

  /// Envoie les 13 paramètres vidéo/audio en direct vers EECC Studio sans couper la connexion.
  void sendCameraSettings(Map<String, dynamic> settings) {
    if (!_isConnected || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(jsonEncode({
        'type': 'camera_settings',
        'stream_name': _assignedSlot,
        'payload': settings,
      }));
    } catch (_) {}
  }

  Future<void> connect({bool useSession = false}) async {
    _userLeft = false;
    if (!useSession) {
      _sessionId = null;
      _retry = 0;
    }
    await _open(useSession: useSession && _sessionId != null);
  }

  Future<void> reconnect() => connect(useSession: true);

  Future<void> _open({required bool useSession}) async {
    final generation = ++_generation;
    _retryTimer?.cancel();
    _handshakeTimeoutTimer?.cancel();
    _closeSocket();
    _markDisconnected();
    _setPhase(useSession ? StudioLinkPhase.reconnecting : StudioLinkPhase.connecting);
    _lastRejectCode = null;

    final token = useSession ? _sessionId : config.token;
    if (token == null || token.isEmpty) {
      _setPhase(StudioLinkPhase.disconnected);
      onRejected?.call('session_unknown', 'Session inconnue. Scannez un nouveau QR.');
      return;
    }

    WebSocket socket;
    try {
      socket = await WebSocket.connect(config.controlWebSocketUrl).timeout(handshakeTimeout);
    } catch (error) {
      if (generation != _generation || _userLeft) return;
      _lastRejectCode = 'network';
      _markDisconnected();
      _setPhase(StudioLinkPhase.disconnected);
      onRejected?.call('network', 'Connexion impossible : $error');
      return;
    }
    if (generation != _generation || _userLeft) {
      socket.close();
      return;
    }

    try {
      final channel = IOWebSocketChannel(socket);
      _wsChannel = channel;
      _wsSubscription = channel.stream.listen(
        (data) {
          if (generation == _generation) _handleIncomingMessage(data);
        },
        onDone: () {
          if (generation == _generation) _onSocketClosed();
        },
        onError: (_) {
          if (generation == _generation) _onSocketClosed();
        },
        cancelOnError: true,
      );
      channel.sink.add(jsonEncode({
        'type': 'handshake',
        'role': 'camera_source',
        'token': token,
        'reconnect': useSession,
        'display_name': config.displayName,
        'device_model': 'EECC Caméra',
        'device_id': _deviceId,
        'protocol_version': 'eecc-lan-1',
        'video_codecs': videoCodecs,
        'audio_codecs': audioCodecs,
      }));
      _handshakeTimeoutTimer?.cancel();
      _handshakeTimeoutTimer = Timer(handshakeTimeout, () {
        if (_isConnected || _userLeft || generation != _generation) return;
        _lastRejectCode = 'timeout';
        _markDisconnected();
        _setPhase(StudioLinkPhase.disconnected);
        onRejected?.call(
          'timeout',
          'La régie n\'a pas répondu. Vérifiez l\'adresse, le pare-feu du PC et que le téléphone n\'est pas isolé du Wi-Fi.',
        );
        _closeSocket();
      });
    } catch (error) {
      if (generation != _generation || _userLeft) return;
      _lastRejectCode = 'network';
      _markDisconnected();
      _setPhase(StudioLinkPhase.disconnected);
      onRejected?.call('network', 'Connexion impossible : $error');
    }
  }

  /// Envoie un paquet son (voir [AudioPayload]) si la régie l'a accepté.
  void sendAudio(List<int> packet) {
    if (!_isConnected || !_audioAccepted || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(packet);
      _bytesSentThisSecond += packet.length;
    } catch (_) {
      _onSocketClosed();
    }
  }

  /// Envoie une image JPEG ou un paquet H.264 (voir [VideoPacket]).
  /// Les paramètres H.264 (SPS/PPS) ne comptent pas comme une image.
  void sendVideoFrame(List<int> bytes, {bool countsAsFrame = true}) {
    if (!_isConnected || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(bytes);
      _lastSentCodec = VideoPacket.hasSignature(bytes) ? 'H.264' : 'JPEG';
      if (countsAsFrame) _framesSentThisSecond++;
      _bytesSentThisSecond += bytes.length;
      final elapsedMs = DateTime.now().difference(_lastRateCalculation).inMilliseconds;
      if (elapsedMs >= 1000) {
        _currentRealFps = ((_framesSentThisSecond * 1000) / elapsedMs).round();
        _currentRealBitrateKbps = ((_bytesSentThisSecond * 8) / elapsedMs).round();
        _framesSentThisSecond = 0;
        _bytesSentThisSecond = 0;
        _lastRateCalculation = DateTime.now();
        onMetricsUpdated?.call(_currentRealFps, _currentRealBitrateKbps);
      }
    } catch (_) {
      _onSocketClosed();
    }
  }

  /// Émet une offre SDP WebRTC vers EECC Studio
  void sendWebRtcOffer(String sdp, {String codec = 'H264', int fps = 300, String resolution = '16K UHD'}) {
    if (!_isConnected || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(jsonEncode({
        'type': 'sdp_offer',
        'sdp': sdp,
        'codec': codec,
        'fps': fps,
        'resolution': resolution,
      }));
    } catch (_) {
      _onSocketClosed();
    }
  }

  /// Émet une réponse SDP WebRTC vers EECC Studio
  void sendWebRtcAnswer(String sdp) {
    if (!_isConnected || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(jsonEncode({
        'type': 'sdp_answer',
        'sdp': sdp,
      }));
    } catch (_) {
      _onSocketClosed();
    }
  }

  /// Émet un candidat ICE vers EECC Studio
  void sendIceCandidate(String candidate, {String? sdpMid, int sdpMLineIndex = 0}) {
    if (!_isConnected || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(jsonEncode({
        'type': 'ice_candidate',
        'candidate': candidate,
        'sdpMid': sdpMid,
        'sdpMLineIndex': sdpMLineIndex,
      }));
    } catch (_) {
      _onSocketClosed();
    }
  }

  /// Annonce les capacités matérielles du smartphone (codecs, FPS max, résolution max)
  void sendWebRtcCapabilities({List<String> codecs = const ['H264', 'HEVC'], int maxFps = 300, String maxResolution = '16K UHD'}) {
    if (!_isConnected || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(jsonEncode({
        'type': 'webrtc_capabilities',
        'codecs': codecs,
        'max_fps': maxFps,
        'max_resolution': maxResolution,
      }));
    } catch (_) {
      _onSocketClosed();
    }
  }

  /// Confirme l'état de préparation du flux WebRTC
  void sendWebRtcReady(bool isReady) {
    if (!_isConnected || _wsChannel == null) return;
    try {
      _wsChannel?.sink.add(jsonEncode({
        'type': 'webrtc_ready',
        'ready': isReady,
      }));
    } catch (_) {
      _onSocketClosed();
    }
  }

  void _handleIncomingMessage(dynamic rawData) {
    if (rawData is! String) return;
    try {
      final message = jsonDecode(rawData) as Map<String, dynamic>;
      final type = message['type'] as String?;
      if (type == 'handshake_ack') {
        final session = message['session_id'];
        if (session is! String || session.trim().isEmpty) {
          _lastRejectCode = 'session_invalid';
          _markDisconnected();
          _setPhase(StudioLinkPhase.disconnected);
          onRejected?.call('session_invalid', 'Accusé sans session. La liaison n\'est pas établie.');
          _closeSocket();
          return;
        }
        _handshakeTimeoutTimer?.cancel();
        _retry = 0;
        _lastRejectCode = null;
        _sessionId = session.trim();
        _assignedSlot = message['assigned_slot'] as String? ?? '';
        _slotNumber = message['slot_number'] as int? ?? 0;
        // Une régie ancienne ne répond rien sur ce point : elle ne lit que le JPEG.
        _videoTransport = message['video_transport'] == 'h264' && videoCodecs.contains('h264') ? 'h264' : 'jpeg';
        final audio = message['audio_transport'];
        _audioAccepted = audio is String && audio.isNotEmpty && audioCodecs.contains(audio);
        if (_assignedSlot.isNotEmpty) {
          onSlotAssigned?.call(_assignedSlot, _slotNumber);
        }
        _isConnected = true;
        _setPhase(StudioLinkPhase.connected);
        onVideoTransportChanged?.call(_videoTransport);
        onConnectionStatusChanged(true);
        onStatus?.call(_assignedSlot.isEmpty ? 'Session $_sessionId' : 'Session $_assignedSlot');
        _initBatteryMonitoring();
        _startTelemetryLoop();
        _startHeartbeat();
      } else if (type == 'handshake_reject') {
        _handshakeTimeoutTimer?.cancel();
        _isConnected = false;
        final code = message['code'] as String? ?? 'rejected';
        final text = message['message'] as String? ?? 'La régie a refusé la connexion.';
        _lastRejectCode = code;
        if (code == 'session_unknown' || code == 'session_expired' || code == 'token_used' || code == 'session_invalid') {
          _sessionId = null;
        }
        _markDisconnected();
        _setPhase(StudioLinkPhase.disconnected);
        onRejected?.call(code, text);
        _closeSocket();
      } else if (type == 'tally') {
        final state = message['state'] as String? ?? 'standby';
        switch (state) {
          case 'program':
            _currentTally = TallyState.program;
            break;
          case 'preview':
            _currentTally = TallyState.preview;
            break;
          default:
            _currentTally = TallyState.standby;
        }
        onTallyChanged(_currentTally);
      } else if (type == 'command') {
        onRemoteCommandReceived?.call(message['command'] as String? ?? '', message['payload']);
      } else if (type == 'key_frame_request') {
        onKeyFrameRequested?.call();
      } else if (type == 'video_transport') {
        // La régie ne peut plus décoder le H.264 (ffmpeg absent ou en échec) : retour au JPEG.
        final transport = message['transport'] == 'h264' && videoCodecs.contains('h264') ? 'h264' : 'jpeg';
        if (transport != _videoTransport) {
          _videoTransport = transport;
          onVideoTransportChanged?.call(transport);
        }
      } else if (type == 'sdp_offer') {
        onWebRtcOfferReceived?.call(
          message['sdp'] as String? ?? '',
          message['codec'] as String? ?? 'H264',
          (message['fps'] as int?) ?? 300,
          message['resolution'] as String? ?? '16K UHD',
        );
      } else if (type == 'sdp_answer') {
        onWebRtcAnswerReceived?.call(message['sdp'] as String? ?? '');
      } else if (type == 'ice_candidate') {
        onIceCandidateReceived?.call(
          message['candidate'] as String? ?? '',
          message['sdpMid'] as String?,
          (message['sdpMLineIndex'] as int?) ?? 0,
        );
      } else if (type == 'webrtc_ready') {
        onWebRtcReadyReceived?.call(message['ready'] as bool? ?? true);
      }
    } catch (_) {}
  }

  void _startHeartbeat() {
    _heartbeatTimer?.cancel();
    _heartbeatTimer = Timer.periodic(const Duration(seconds: 2), (_) {
      if (!_isConnected || _wsChannel == null) return;
      try {
        _wsChannel?.sink.add(jsonEncode({
          'type': 'ping',
          'time': DateTime.now().millisecondsSinceEpoch,
        }));
      } catch (_) {
        _onSocketClosed();
      }
    });
  }

  Future<void> _initBatteryMonitoring() async {
    try {
      _lastBatteryLevel = await _battery.batteryLevel;
      final state = await _battery.batteryState;
      _isCharging = state == BatteryState.charging || state == BatteryState.full;
    } catch (_) {
      _lastBatteryLevel = -1;
      _isCharging = false;
    }
  }

  void _startTelemetryLoop() {
    _telemetryTimer?.cancel();
    _telemetryTimer = Timer.periodic(const Duration(seconds: 1), (_) async {
      if (!_isConnected || _wsChannel == null) return;
      try {
        _lastBatteryLevel = await _battery.batteryLevel;
        final state = await _battery.batteryState;
        _isCharging = state == BatteryState.charging || state == BatteryState.full;
      } catch (_) {}

      final telemetry = DeviceTelemetry(
        batteryLevel: _lastBatteryLevel < 0 ? 0 : _lastBatteryLevel,
        isCharging: _isCharging,
        audioLevelNormalized: _currentAudioLevel,
        currentBitrateKbps: _currentRealBitrateKbps,
        fps: _currentRealFps,
        droppedFrames: 0,
        resolution: currentResolution,
        codec: _lastSentCodec,
      );
      try {
        _wsChannel?.sink.add(jsonEncode({
          'type': 'telemetry',
          'stream_name': _assignedSlot,
          'payload': {
            ...telemetry.toJson(),
            if (_lastBatteryLevel < 0) 'battery_level': null,
          },
        }));
      } catch (_) {
        _onSocketClosed();
      }
    });
  }

  void updateAudioLevel(double level) {
    _currentAudioLevel = level.clamp(0.0, 1.0);
  }

  void _onSocketClosed() {
    final wasConnected = _isConnected;
    _isConnected = false;
    _videoTransport = 'jpeg';
    _audioAccepted = false;
    _currentTally = TallyState.standby;
    _handshakeTimeoutTimer?.cancel();
    _telemetryTimer?.cancel();
    _heartbeatTimer?.cancel();
    _closeSocket();
    if (wasConnected) onConnectionStatusChanged(false);
    onTallyChanged(TallyState.standby);
    if (!wasConnected && _lastRejectCode == null) {
      _lastRejectCode = 'network';
    }
    final decision = ReconnectPolicy.decide(
      userLeft: _userLeft,
      hasSession: _sessionId != null,
      rejectCode: _lastRejectCode,
      attempts: _retry,
    );
    if (!decision.retry) {
      _setPhase(StudioLinkPhase.disconnected);
      if (decision.message.isNotEmpty) onStatus?.call(decision.message);
      return;
    }
    _retry += 1;
    _setPhase(StudioLinkPhase.reconnecting);
    onStatus?.call(decision.message);
    _retryTimer?.cancel();
    _retryTimer = Timer(decision.delay, () {
      if (!_userLeft) {
        _open(useSession: true);
      }
    });
  }

  void _closeSocket() {
    _wsSubscription?.cancel();
    _wsSubscription = null;
    try {
      _wsChannel?.sink.close();
    } catch (_) {}
    _wsChannel = null;
  }

  void dispose() => disconnect();

  void disconnect({bool release = true}) {
    _userLeft = true;
    _retryTimer?.cancel();
    _handshakeTimeoutTimer?.cancel();
    _telemetryTimer?.cancel();
    _heartbeatTimer?.cancel();
    if (release && _isConnected && _wsChannel != null) {
      try {
        _wsChannel?.sink.add(jsonEncode({'type': 'bye'}));
      } catch (_) {}
    }
    if (release) _sessionId = null;
    _closeSocket();
    _markDisconnected();
    _setPhase(StudioLinkPhase.disconnected);
    _currentTally = TallyState.standby;
    onTallyChanged(TallyState.standby);
  }

  void _markDisconnected() {
    final was = _isConnected;
    _isConnected = false;
    if (was) onConnectionStatusChanged(false);
  }

  void _setPhase(StudioLinkPhase phase) {
    if (_phase == phase) return;
    _phase = phase;
    onPhaseChanged?.call(phase);
  }
}
