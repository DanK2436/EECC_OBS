import 'dart:async';
import 'dart:io';
import 'dart:math' as math;
import 'dart:typed_data';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:camera/camera.dart';
import '../audio/phone_microphone_channel.dart';
import '../constants/colors.dart';
import '../constants/typography.dart';
import '../models/live_camera_settings.dart';
import '../models/session_config.dart';
import '../pairing/studio_link_phase.dart';
import '../services/router_supabase_sync_service.dart';
import '../services/studio_connection_service.dart';
import '../video/h264_encoder_channel.dart';
import '../video/video_packet.dart';

/// Écran Caméra Active d'EECC Caméra
/// Supporte les 13 réglages colorimétriques & audio en direct sans coupure de connexion
/// et la synchronisation continue routeur + Supabase.
class CameraActiveScreen extends StatefulWidget {
  final StudioSessionConfig config;

  const CameraActiveScreen({super.key, required this.config});

  @override
  State<CameraActiveScreen> createState() => _CameraActiveScreenState();
}

class _CameraActiveScreenState extends State<CameraActiveScreen> with WidgetsBindingObserver {
  static const MethodChannel _device = MethodChannel('cd.eecc.camera/device');
  late StudioConnectionService _connectionService;
  Timer? _supabaseSyncTimer;

  // États réseau et Studio
  TallyState _tally = TallyState.standby;
  StudioLinkPhase _phase = StudioLinkPhase.disconnected;
  bool _isConnected = false;
  bool _supabaseSynced = false;
  bool _isStreamingFrames = false;
  bool _isCapturing = false;
  String _activeSlotName = '';
  int _activeSlotNumber = 0;
  int _measuredFps = 0;
  int _measuredBitrate = 0;
  String? _linkMessage;

  // Contrôleur matériel de la caméra
  CameraController? _cameraController;
  List<CameraDescription> _availableCameras = [];
  int _selectedCameraIndex = 0;
  bool _isCameraInitialized = false;
  String? _cameraErrorMessage;

  // Contrôles optiques & panneau 13 réglages temps réel (sans coupure)
  bool _isTorchOn = false;
  bool _isScreenLocked = false;
  bool _showSettingsPanel = false;
  final LiveCameraSettings _liveSettings = LiveCameraSettings();
  double _minExposureOffset = -2.0;
  double _maxExposureOffset = 2.0;

  double _currentZoom = 1.0;
  double _minZoom = 1.0;
  double _maxZoom = 4.0;
  double _baseScale = 1.0;

  // 720p par défaut : flux continu fiable sur le Wi-Fi de l'église.
  ResolutionPreset _currentResolution = ResolutionPreset.high;
  int _targetFps = 30;
  // En repli JPEG, au-delà de 25 i/s les images s'accumulent dans le téléphone.
  static const int _jpegMaxFps = 25;
  final FramePacer _pacer = FramePacer(30);
  final Stopwatch _videoClock = Stopwatch()..start();

  // Flux vidéo continu H.264 (encodeur matériel), JPEG en repli.
  final H264EncoderChannel _h264 = H264EncoderChannel();
  final H264PacketAssembler _h264Packets = H264PacketAssembler();
  bool _h264Supported = false;
  bool _h264Failed = false;
  bool _h264Running = false;
  int _h264Session = 0;
  int _h264Width = 0;
  int _h264Height = 0;
  int _h264Fps = 0;

  // Son du micro, envoyé à la régie (piste « Audio Caméra Mobile »).
  final PhoneMicrophoneChannel _microphone = PhoneMicrophoneChannel();
  final ValueNotifier<double> _micLevel = ValueNotifier<double>(0);
  bool _micRunning = false;
  bool _micStarting = false;
  bool _isFlipped180 = false;
  bool _showRuleOfThirds = false;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    SystemChrome.setPreferredOrientations([
      DeviceOrientation.landscapeLeft,
      DeviceOrientation.landscapeRight,
    ]);

    _initHardwareCameras();
    _initStudioConnection();
    _startSupabaseRouterSync();
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    _supabaseSyncTimer?.cancel();
    _keepAwake(false);
    _stopContinuousStreaming();
    _h264.dispose();
    _microphone.dispose();
    _micLevel.dispose();
    _cameraController?.dispose();
    _connectionService.dispose();
    SystemChrome.setPreferredOrientations([
      DeviceOrientation.portraitUp,
    ]);
    super.dispose();
  }

  void _startSupabaseRouterSync() {
    _syncSupabaseNow();
    _supabaseSyncTimer = Timer.periodic(const Duration(seconds: 6), (_) {
      if (mounted) _syncSupabaseNow();
    });
  }

  Future<void> _syncSupabaseNow() async {
    final ok = await RouterSupabaseSyncService.syncCameraSession(
      config: widget.config,
      deviceId: _connectionService.deviceId,
      settings: _liveSettings,
    );
    if (mounted && ok != _supabaseSynced) {
      setState(() => _supabaseSynced = ok);
    }
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (_cameraController == null || !_cameraController!.value.isInitialized) return;
    if (state == AppLifecycleState.inactive) {
      _stopContinuousStreaming();
      _cameraController?.dispose();
    } else if (state == AppLifecycleState.resumed) {
      if (_availableCameras.isNotEmpty) {
        _setupCameraController(_availableCameras[_selectedCameraIndex]);
      }
    }
  }

  Future<void> _initHardwareCameras() async {
    try {
      _availableCameras = await availableCameras();
      if (_availableCameras.isNotEmpty) {
        _selectedCameraIndex = 0;
        await _setupCameraController(_availableCameras[_selectedCameraIndex]);
      } else {
        setState(() {
          _cameraErrorMessage = 'Aucun capteur caméra détecté sur cet appareil.';
        });
      }
    } catch (e) {
      setState(() {
        _cameraErrorMessage = 'Erreur d\'accès au capteur caméra : $e';
      });
    }
  }

  Future<void> _setupCameraController(CameraDescription description) async {
    await _cameraController?.dispose();

    final controller = CameraController(
      description,
      _currentResolution,
      enableAudio: true, // On garde le flux ouvert et on mute dynamiquement sans réinitialiser la caméra
      imageFormatGroup: Platform.isAndroid ? ImageFormatGroup.yuv420 : ImageFormatGroup.bgra8888,
    );

    _cameraController = controller;

    try {
      await controller.initialize();
      try {
        await controller.unlockCaptureOrientation();
      } catch (_) {}
      _minZoom = await controller.getMinZoomLevel();
      _maxZoom = (await controller.getMaxZoomLevel()).clamp(1.0, 5.0);
      try {
        _minExposureOffset = await controller.getMinExposureOffset();
        _maxExposureOffset = await controller.getMaxExposureOffset();
      } catch (_) {}

      _connectionService.setResolution(_getResolutionLabel(_currentResolution));

      if (mounted) {
        setState(() {
          _isCameraInitialized = true;
          _cameraErrorMessage = null;
        });
      }

      if (_isConnected) {
        _startContinuousStreaming();
      }
    } catch (e) {
      if (mounted) {
        setState(() {
          _cameraErrorMessage = 'Initialisation capteur échouée : $e';
        });
      }
    }
  }

  void _initStudioConnection() {
    _connectionService = StudioConnectionService(
      config: widget.config.copyWith(
        fps: _targetFps,
        targetResolution: _getResolutionLabel(_currentResolution),
      ),
      onTallyChanged: (newTally) {
        if (mounted) setState(() => _tally = newTally);
      },
      onConnectionStatusChanged: (connected) {
        if (mounted) {
          setState(() => _isConnected = connected);
          _keepAwake(connected);
          if (connected) {
            _startContinuousStreaming();
            _connectionService.sendCameraSettings(_liveSettings.toJson());
          } else {
            _stopContinuousStreaming();
          }
        }
      },
      onPhaseChanged: (phase) {
        if (mounted) setState(() => _phase = phase);
      },
      onSlotAssigned: (slot, number) {
        if (mounted) {
          setState(() {
            _activeSlotName = slot;
            _activeSlotNumber = number;
          });
        }
      },
      onMetricsUpdated: (fps, bitrate) {
        if (mounted) {
          setState(() {
            _measuredFps = fps;
            _measuredBitrate = bitrate;
          });
        }
      },
      onRemoteCommandReceived: (command, payload) {
        if (command == 'toggle_torch') {
          _toggleTorch();
        }
      },
      onRejected: (code, message) {
        if (mounted) setState(() => _linkMessage = message);
      },
      onStatus: (status) {
        if (mounted) setState(() => _linkMessage = status);
      },
      onVideoTransportChanged: (transport) {
        if (transport != 'h264') _stopH264();
        if (mounted) setState(() {});
      },
      onKeyFrameRequested: () {
        if (!_h264Running) return;
        if (_h264Packets.config == null) {
          // Paramètres SPS/PPS perdus : l'encodeur repart à l'image suivante et les redonne.
          _h264Running = false;
        } else {
          _h264.requestKeyFrame();
        }
      },
    );

    _connectionService.setResolution(_getResolutionLabel(_currentResolution));
    _h264.listen(onChunk: _onEncodedChunk, onError: _onH264Error);
    _microphone.listen(onChunk: _onMicrophoneChunk, onError: _onMicrophoneError);
    _connectWithVideoCapabilities();
  }

  /// Annonce à la régie les formats que ce téléphone sait produire, puis se connecte.
  Future<void> _connectWithVideoCapabilities() async {
    final supported = Platform.isAndroid && await H264EncoderChannel.isSupported();
    if (!mounted) return;
    _h264Supported = supported;
    _connectionService.videoCodecs = supported ? const ['h264', 'jpeg'] : const ['jpeg'];
    _connectionService.audioCodecs = Platform.isAndroid ? const [AudioPayload.codec] : const [];
    _connectionService.connect();
  }

  bool get _useH264 =>
      _h264Supported && !_h264Failed && _connectionService.videoTransport == 'h264';

  void _onEncodedChunk(EncodedVideoChunk chunk) {
    if (!_h264Running || !_isConnected) return;
    final packet = _h264Packets.build(chunk.kind, chunk.timestampUs, chunk.data);
    if (packet == null) return;
    _connectionService.sendVideoFrame(
      packet,
      countsAsFrame: chunk.kind != VideoPacketKind.config.code,
    );
  }

  void _onH264Error(String message) {
    // L'encodeur a lâché : on continue en images JPEG pour toute la séance.
    _h264Failed = true;
    _stopH264();
    if (mounted) setState(() {});
  }

  void _stopH264() {
    _h264Session++;
    if (!_h264Running && _h264Width == 0) return;
    _h264Running = false;
    _h264Width = 0;
    _h264Height = 0;
    _h264Fps = 0;
    _h264Packets.reset();
    _h264.stop();
  }

  /// Confie l'image à l'encodeur H.264 ; le démarre (ou le redémarre) si la taille ou la cadence change.
  Future<bool> _encodeH264(CameraImage image) async {
    final width = image.width;
    final height = image.height;
    if (!_h264Running || width != _h264Width || height != _h264Height || _targetFps != _h264Fps) {
      final session = ++_h264Session;
      _h264Running = false;
      await _h264.stop();
      _h264Packets.reset();
      final started = await _h264.start(
        width: width,
        height: height,
        fps: _targetFps,
        bitrate: H264Settings.bitrateFor(width, height, _targetFps),
      );
      // Arrêté pendant le démarrage (déconnexion, repli JPEG) : l'arrêt a déjà été transmis.
      if (session != _h264Session) return true;
      if (!started) {
        _h264Failed = true;
        _h264Running = false;
        _h264Width = 0;
        if (mounted) setState(() {});
        return false;
      }
      _h264Running = true;
      _h264Width = width;
      _h264Height = height;
      _h264Fps = _targetFps;
      if (mounted) setState(() {});
    }
    return _h264.encode(image);
  }

  /// Micro ouvert seulement quand il sert : relié, régie qui accepte le son, bouton « Micro » actif.
  bool get _microphoneWanted =>
      _isConnected && _isStreamingFrames && _connectionService.audioAccepted && !_liveSettings.isMuted;

  Future<void> _updateMicrophone() async {
    final wanted = _microphoneWanted;
    if (wanted == (_micRunning || _micStarting)) return;
    if (!wanted) {
      _stopMicrophone();
      return;
    }
    _micStarting = true;
    final opened = await _microphone.start();
    _micStarting = false;
    if (!mounted || !_microphoneWanted) {
      // Micro coupé ou liaison perdue pendant l'ouverture.
      if (opened) await _microphone.stop();
      return;
    }
    if (!opened) {
      ScaffoldMessenger.maybeOf(context)?.showSnackBar(const SnackBar(
        content: Text('Micro indisponible : autorisation refusée ou micro déjà utilisé. La vidéo continue sans le son.'),
      ));
    }
    setState(() => _micRunning = opened);
  }

  void _stopMicrophone() {
    final wasActive = _micRunning || _micStarting;
    _micRunning = false;
    _micLevel.value = 0;
    _connectionService.updateAudioLevel(0);
    if (wasActive) _microphone.stop();
  }

  void _onMicrophoneChunk(MicrophoneChunk chunk) {
    if (!_micRunning || _liveSettings.isMuted) return;
    _micLevel.value = chunk.level;
    _connectionService.updateAudioLevel(chunk.level);
    _connectionService.sendAudio(AudioPayload.packet(
      chunk.timestampUs,
      PhoneMicrophoneChannel.sampleRate,
      PhoneMicrophoneChannel.channels,
      chunk.pcm,
    ));
  }

  void _onMicrophoneError(String message) {
    _micRunning = false;
    if (!mounted) return;
    _micLevel.value = 0;
    _connectionService.updateAudioLevel(0);
    setState(() {});
    ScaffoldMessenger.maybeOf(context)?.showSnackBar(SnackBar(content: Text(message)));
  }

  Future<void> _keepAwake(bool on) async {
    try {
      await _device.invokeMethod('keepAwake', {'on': on});
    } catch (_) {}
  }

  Future<void> _startContinuousStreaming() async {
    _isStreamingFrames = true;
    _updateMicrophone();
    final controller = _cameraController;
    if (controller == null || !controller.value.isInitialized) return;
    if (controller.value.isStreamingImages) return;
    try {
      await controller.startImageStream(_onSensorFrame);
    } catch (_) {
      _captureLoop();
    }
  }

  void _stopContinuousStreaming() {
    _isStreamingFrames = false;
    final controller = _cameraController;
    if (controller != null && controller.value.isStreamingImages) {
      controller.stopImageStream();
    }
    _stopH264();
    _stopMicrophone();
    _pacer.reset();
  }

  Future<void> _onSensorFrame(CameraImage image) async {
    if (!_isStreamingFrames || !_isConnected || _isCapturing) return;
    final useH264 = _useH264;
    // Cadence régulière : on saute les images en trop au lieu de les empiler.
    _pacer.fps = useH264 ? _targetFps : math.min(_targetFps, _jpegMaxFps);
    if (!_pacer.shouldSend(_videoClock.elapsedMicroseconds)) return;
    _isCapturing = true;
    try {
      if (useH264 && image.planes.length >= 3) {
        if (await _encodeH264(image)) return;
        // Encodeur indisponible : cette image part en JPEG.
      }
      if (image.format.group == ImageFormatGroup.jpeg && image.planes.isNotEmpty) {
        _connectionService.sendVideoFrame(image.planes.first.bytes);
        return;
      }
      if (image.planes.length >= 3) {
        final jpeg = await _device.invokeMethod<Uint8List>('yuvToJpeg', {
          'y': image.planes[0].bytes,
          'u': image.planes[1].bytes,
          'v': image.planes[2].bytes,
          'width': image.width,
          'height': image.height,
          'yRowStride': image.planes[0].bytesPerRow,
          'uvRowStride': image.planes[1].bytesPerRow,
          'uvPixelStride': image.planes[1].bytesPerPixel ?? 1,
          'quality': 85,
        });
        if (jpeg != null && jpeg.isNotEmpty) {
          _connectionService.sendVideoFrame(jpeg);
        }
        return;
      }
      final nv21 = _nv21(image);
      if (nv21 == null) return;
      final jpeg = await _device.invokeMethod<Uint8List>('jpeg', {
        'nv21': nv21,
        'width': image.width,
        'height': image.height,
      });
      if (jpeg != null && jpeg.isNotEmpty) {
        _connectionService.sendVideoFrame(jpeg);
      }
    } catch (_) {
    } finally {
      _isCapturing = false;
    }
  }

  Uint8List? _nv21(CameraImage image) {
    if (image.planes.length < 3 || image.width <= 0 || image.height <= 0) return null;
    final width = image.width;
    final height = image.height;
    final yPlane = image.planes[0];
    final uPlane = image.planes[1];
    final vPlane = image.planes[2];
    final out = Uint8List(width * height + (width * height) ~/ 2);
    var offset = 0;
    for (var row = 0; row < height; row++) {
      final start = row * yPlane.bytesPerRow;
      out.setRange(offset, offset + width, yPlane.bytes, start);
      offset += width;
    }
    final uvRow = uPlane.bytesPerRow;
    final uvPixel = uPlane.bytesPerPixel ?? 1;
    for (var row = 0; row < height ~/ 2; row++) {
      for (var col = 0; col < width ~/ 2; col++) {
        final index = row * uvRow + col * uvPixel;
        if (offset + 1 >= out.length || index >= vPlane.bytes.length || index >= uPlane.bytes.length) {
          return out;
        }
        out[offset++] = vPlane.bytes[index];
        out[offset++] = uPlane.bytes[index];
      }
    }
    return out;
  }

  Future<void> _captureLoop() async {
    while (_isStreamingFrames && mounted) {
      if (_isConnected &&
          !_isCapturing &&
          _cameraController != null &&
          _cameraController!.value.isInitialized &&
          !_cameraController!.value.isTakingPicture) {
        _isCapturing = true;
        try {
          final xfile = await _cameraController!.takePicture();
          final bytes = await xfile.readAsBytes();
          _connectionService.sendVideoFrame(bytes);
          try {
            await File(xfile.path).delete();
          } catch (_) {}
        } catch (_) {
        } finally {
          _isCapturing = false;
        }
      }
      final int targetDelayMs = (1000 / _targetFps).floor();
      if (targetDelayMs <= 3) {
        await Future.delayed(Duration.zero);
      } else {
        await Future.delayed(Duration(milliseconds: targetDelayMs));
      }
    }
  }

  Future<void> _switchCamera() async {
    if (_availableCameras.length < 2) return;
    _selectedCameraIndex = (_selectedCameraIndex + 1) % _availableCameras.length;
    await _setupCameraController(_availableCameras[_selectedCameraIndex]);
  }

  Future<void> _toggleTorch() async {
    if (_cameraController == null || !_cameraController!.value.isInitialized) return;
    try {
      if (_isTorchOn) {
        await _cameraController!.setFlashMode(FlashMode.off);
      } else {
        await _cameraController!.setFlashMode(FlashMode.torch);
      }
      setState(() => _isTorchOn = !_isTorchOn);
    } catch (_) {}
  }

  Future<void> _applyLiveSettingChange({bool applyExposure = false}) async {
    if (applyExposure && _cameraController != null && _cameraController!.value.isInitialized) {
      try {
        final clamped = _liveSettings.exposure.clamp(_minExposureOffset, _maxExposureOffset);
        await _cameraController!.setExposureOffset(clamped);
      } catch (_) {}
    }
    if (_liveSettings.isMuted) {
      _connectionService.updateAudioLevel(0);
    }
    // Bouton « Micro / Coupé » : le micro est fermé quand le son est coupé.
    _updateMicrophone();
    _connectionService.sendCameraSettings(_liveSettings.toJson());
    setState(() {});
  }

  // Définitions réelles du plugin caméra sur Android (high = 720p, medium = 480p).
  String _getResolutionLabel(ResolutionPreset preset) {
    switch (preset) {
      case ResolutionPreset.max:
        return 'Maximum du capteur';
      case ResolutionPreset.ultraHigh:
        return '4K (2160p)';
      case ResolutionPreset.veryHigh:
        return '1080p';
      case ResolutionPreset.high:
        return '720p';
      case ResolutionPreset.medium:
        return '480p';
      case ResolutionPreset.low:
        return '240p';
    }
  }

  Color _getTallyColor() {
    if (_phase != StudioLinkPhase.connected) return EeccCamColors.tallyStandby;
    switch (_tally) {
      case TallyState.program:
        return EeccCamColors.tallyProgram;
      case TallyState.preview:
        return EeccCamColors.tallyPreview;
      case TallyState.standby:
        return EeccCamColors.tallyStandby;
    }
  }

  String _getTallyLabel() {
    if (_phase != StudioLinkPhase.connected) return 'Non relié à la régie';
    switch (_tally) {
      case TallyState.program:
        return 'À l\'antenne';
      case TallyState.preview:
        return 'En aperçu';
      case TallyState.standby:
        return 'En attente';
    }
  }

  bool get _onAir => _phase == StudioLinkPhase.connected && _tally == TallyState.program;

  @override
  Widget build(BuildContext context) {
    final tallyColor = _getTallyColor();

    return Scaffold(
      backgroundColor: Colors.black,
      body: Stack(
        fit: StackFit.expand,
        children: [
          // 1. APERÇU VIDÉO TEMPS RÉEL (ColorFiltered applique les 13 réglages sans coupure)
          if (_isCameraInitialized && _cameraController != null)
            GestureDetector(
              onScaleStart: (details) => _baseScale = _currentZoom,
              onScaleUpdate: (details) async {
                final newZoom = (_baseScale * details.scale).clamp(_minZoom, _maxZoom);
                if (newZoom != _currentZoom) {
                  _currentZoom = newZoom;
                  await _cameraController!.setZoomLevel(_currentZoom);
                }
              },
              child: Center(
                child: AspectRatio(
                  aspectRatio: _cameraController!.value.aspectRatio,
                  child: Transform.rotate(
                    angle: _isFlipped180 ? 3.141592653589793 : 0.0,
                    child: ColorFiltered(
                      colorFilter: _liveSettings.buildPreviewColorFilter(),
                      child: CameraPreview(_cameraController!),
                    ),
                  ),
                ),
              ),
            )
          else if (_cameraErrorMessage != null)
            Center(
              child: Padding(
                padding: const EdgeInsets.all(24),
                child: Text(
                  _cameraErrorMessage!,
                  textAlign: TextAlign.center,
                  style: CamType.ui(size: 15, height: 1.45),
                ),
              ),
            )
          else
            const Center(child: CircularProgressIndicator(color: EeccCamColors.accent)),

          // 1.5 GRILLE DE COMPOSITION
          if (_showRuleOfThirds)
            Positioned.fill(
              child: IgnorePointer(
                child: CustomPaint(painter: _RuleOfThirdsPainter()),
              ),
            ),

          // 2. CADRE D'ÉTAT : l'anneau rouge du logo EECC quand on est à l'antenne.
          // Épais (12 px) pour être vu à 5 m ; vert fin en aperçu ; presque invisible en attente.
          Positioned.fill(
            child: IgnorePointer(
              child: Container(
                decoration: BoxDecoration(
                  borderRadius: BorderRadius.circular(_onAir ? 28 : 0),
                  border: Border.all(
                    color: tallyColor,
                    width: _onAir ? 12 : (_tally == TallyState.preview && _phase == StudioLinkPhase.connected ? 5 : 2),
                  ),
                ),
              ),
            ),
          ),

          // 3. ÉTAT EN UN MOT, en haut au centre
          SafeArea(
            child: Align(
              alignment: Alignment.topCenter,
              child: Container(
                margin: EdgeInsets.symmetric(horizontal: 16, vertical: _onAir ? 18 : 10),
                padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 9),
                decoration: BoxDecoration(
                  color: tallyColor,
                  borderRadius: BorderRadius.circular(24),
                ),
                child: Row(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    // L'anneau : creux à l'antenne (comme le logo), point plein sinon.
                    Container(
                      width: 14,
                      height: 14,
                      decoration: BoxDecoration(
                        shape: BoxShape.circle,
                        color: _onAir ? Colors.transparent : Colors.white,
                        border: Border.all(color: Colors.white, width: 3),
                      ),
                    ),
                    const SizedBox(width: 10),
                    Text(_getTallyLabel(), style: CamType.ui(size: 18, weight: FontWeight.w700)),
                    if (_supabaseSynced) ...[
                      const SizedBox(width: 10),
                      Tooltip(
                        message: 'Réglages synchronisés avec la régie',
                        child: const Icon(Icons.cloud_done_rounded, color: Colors.white, size: 18),
                      ),
                    ],
                  ],
                ),
              ),
            ),
          ),

          // 4. PANNEAU LATÉRAL DE CONTRÔLES
          if (!_isScreenLocked && !_showSettingsPanel)
            Positioned(
              right: 14,
              top: 60,
              bottom: 60,
              child: SingleChildScrollView(
                child: Column(
                  mainAxisAlignment: MainAxisAlignment.center,
                  children: [
                    _buildActionButton(
                      icon: Icons.tune_rounded,
                      label: 'Réglages',
                      isActive: _showSettingsPanel,
                      onTap: () => setState(() => _showSettingsPanel = true),
                    ),
                    const SizedBox(height: 10),
                    _buildActionButton(
                      icon: _liveSettings.isMuted ? Icons.mic_off : Icons.mic,
                      label: _liveSettings.isMuted ? 'Coupé' : 'Micro',
                      isActive: !_liveSettings.isMuted,
                      onTap: () {
                        _liveSettings.isMuted = !_liveSettings.isMuted;
                        _applyLiveSettingChange();
                        _syncSupabaseNow();
                      },
                    ),
                    // Vumètre du son réellement envoyé à la régie.
                    if (_micRunning)
                      Padding(
                        padding: const EdgeInsets.only(top: 4),
                        child: ValueListenableBuilder<double>(
                          valueListenable: _micLevel,
                          builder: (context, level, _) => Container(
                            width: 64,
                            height: 5,
                            alignment: Alignment.centerLeft,
                            decoration: BoxDecoration(
                              color: Colors.white24,
                              borderRadius: BorderRadius.circular(3),
                            ),
                            child: FractionallySizedBox(
                              widthFactor: level.clamp(0.0, 1.0),
                              child: Container(
                                decoration: BoxDecoration(
                                  color: level > 0.9 ? EeccCamColors.tallyProgram : EeccCamColors.tallyPreview,
                                  borderRadius: BorderRadius.circular(3),
                                ),
                              ),
                            ),
                          ),
                        ),
                      ),
                    const SizedBox(height: 10),
                    _buildActionButton(
                      icon: _isTorchOn ? Icons.flash_on : Icons.flash_off,
                      label: 'Torche',
                      isActive: _isTorchOn,
                      onTap: _toggleTorch,
                    ),
                    const SizedBox(height: 10),
                    _buildActionButton(
                      icon: Icons.flip_camera_ios,
                      label: 'Retourner',
                      isActive: false,
                      onTap: _switchCamera,
                    ),
                    const SizedBox(height: 10),
                    _buildActionButton(
                      icon: Icons.high_quality_rounded,
                      label: 'Qualité',
                      isActive: false,
                      onTap: _showHighSpeedSettingsModal,
                    ),
                    const SizedBox(height: 10),
                    _buildActionButton(
                      icon: Icons.lock_open,
                      label: 'Verrou',
                      isActive: false,
                      onTap: () => setState(() => _isScreenLocked = true),
                    ),
                  ],
                ),
              ),
            ),

          // 4.5 TIROIR LIVE DES 13 PARAMÈTRES (APERÇU EN DIRECT SANS COUPURE)
          if (_showSettingsPanel)
            Positioned(
              top: 12,
              right: 12,
              bottom: 58,
              width: (MediaQuery.of(context).size.width * 0.44).clamp(290.0, 390.0),
              child: _buildLive13SettingsDrawer(),
            ),

          // 5. BANDEAU INFÉRIEUR DE TÉLÉMÉTRIE
          Positioned(
            left: 0,
            right: 0,
            bottom: 0,
            child: Container(
              color: EeccCamColors.surface.withOpacity(0.92),
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
              child: SafeArea(
                top: false,
                child: Row(
                  mainAxisAlignment: MainAxisAlignment.spaceBetween,
                  children: [
                    Expanded(
                      child: Row(
                        children: [
                          Icon(
                            _phase == StudioLinkPhase.connected ? Icons.link : Icons.link_off,
                            color: Colors.white,
                            size: 18,
                          ),
                          const SizedBox(width: 6),
                          Flexible(
                            child: Text(
                              _phase == StudioLinkPhase.connected
                                  ? (_activeSlotName.isEmpty ? StudioLinkLabels.connected : _activeSlotName)
                                  : (_linkMessage ?? StudioLinkLabels.badge(_phase)),
                              style: CamType.ui(
                                size: 13,
                                weight: FontWeight.w700,
                                color: _phase == StudioLinkPhase.connected ? EeccCamColors.textMain : EeccCamColors.textSecondary,
                              ),
                              overflow: TextOverflow.ellipsis,
                            ),
                          ),
                          if (_phase != StudioLinkPhase.connected && _connectionService.canReconnect)
                            TextButton(
                              onPressed: () => _connectionService.reconnect(),
                              child: const Text('Reconnecter'),
                            ),
                        ],
                      ),
                    ),
                    Row(
                      children: [
                        if (_isScreenLocked)
                          TextButton(
                            onPressed: () => setState(() => _isScreenLocked = false),
                            child: Text('Déverrouiller', style: CamType.ui(size: 15, weight: FontWeight.w700, color: EeccCamColors.telemetryGauge)),
                          ),
                        if (_phase == StudioLinkPhase.connected) ...[
                          Tooltip(
                            message: _h264Running
                                ? 'Vidéo continue, compressée par le téléphone'
                                : 'Repli : une image JPEG à la fois',
                            child: Text(
                              _h264Running ? 'Vidéo H.264' : 'Images JPEG',
                              style: CamType.figures(color: EeccCamColors.telemetryGauge),
                            ),
                          ),
                          const SizedBox(width: 12),
                        ],
                        Text(
                          _measuredFps > 0 ? '$_measuredFps/$_targetFps i/s' : '$_targetFps i/s',
                          style: CamType.figures(color: EeccCamColors.telemetryGauge),
                        ),
                        const SizedBox(width: 12),
                        Text(
                          _measuredBitrate > 0 ? '$_measuredBitrate kbit/s' : '— kbit/s',
                          style: CamType.figures(color: EeccCamColors.telemetryGauge),
                        ),
                        const SizedBox(width: 8),
                        IconButton(
                          icon: const Icon(Icons.close, color: Colors.white, size: 20),
                          onPressed: () => Navigator.of(context).pop(),
                          tooltip: 'Quitter la diffusion',
                        ),
                      ],
                    ),
                  ],
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }

  Widget _buildLive13SettingsDrawer() {
    return Material(
      color: EeccCamColors.surface.withOpacity(0.94),
      borderRadius: BorderRadius.circular(16),
      child: Container(
        decoration: BoxDecoration(
          borderRadius: BorderRadius.circular(16),
          border: Border.all(color: EeccCamColors.border, width: 1),
        ),
        child: Column(
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 8, 4, 4),
              child: Row(
                children: [
                  Expanded(
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text('Réglages de l\'image', style: CamType.ui(size: 15, weight: FontWeight.w700)),
                        Text('Appliqués sans couper le direct', style: CamType.ui(size: 11, color: EeccCamColors.textSecondary)),
                      ],
                    ),
                  ),
                  TextButton(
                    onPressed: () {
                      _liveSettings.reset();
                      _applyLiveSettingChange(applyExposure: true);
                      _syncSupabaseNow();
                    },
                    child: const Text('Réinitialiser'),
                  ),
                  IconButton(
                    tooltip: 'Fermer les réglages',
                    icon: const Icon(Icons.close, color: Colors.white70, size: 22),
                    onPressed: () {
                      _syncSupabaseNow();
                      setState(() => _showSettingsPanel = false);
                    },
                  ),
                ],
              ),
            ),
            const Divider(height: 1),
            Expanded(
              child: ListView(
                padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
                children: [
                  // 3. Couper le son
                  SwitchListTile(
                    dense: true,
                    contentPadding: EdgeInsets.zero,
                    title: Text('Couper le son', style: CamType.ui(size: 15, weight: FontWeight.w700)),
                    value: _liveSettings.isMuted,
                    activeColor: EeccCamColors.accent,
                    onChanged: (v) {
                      _liveSettings.isMuted = v;
                      _applyLiveSettingChange();
                      _syncSupabaseNow();
                    },
                  ),
                  // 1. Luminosité
                  _sliderRow('Luminosité', _liveSettings.brightness, -1.0, 1.0, (v) {
                    _liveSettings.brightness = v;
                    _applyLiveSettingChange();
                  }),
                  // 2. Teint
                  _sliderRow('Teint', _liveSettings.tint, -1.0, 1.0, (v) {
                    _liveSettings.tint = v;
                    _applyLiveSettingChange();
                  }),
                  // 4. Clarté
                  _sliderRow('Clarté', _liveSettings.clarity, 0.0, 1.0, (v) {
                    _liveSettings.clarity = v;
                    _applyLiveSettingChange();
                  }),
                  // 5. Exposition
                  _sliderRow('Exposition', _liveSettings.exposure, -2.0, 2.0, (v) {
                    _liveSettings.exposure = v;
                    _applyLiveSettingChange(applyExposure: true);
                  }),
                  // 6. Ombre
                  _sliderRow('Ombre', _liveSettings.shadows, -1.0, 1.0, (v) {
                    _liveSettings.shadows = v;
                    _applyLiveSettingChange();
                  }),
                  // 7. Eclairage
                  _sliderRow('Éclairage', _liveSettings.highlights, -1.0, 1.0, (v) {
                    _liveSettings.highlights = v;
                    _applyLiveSettingChange();
                  }),
                  // 8. Contraste
                  _sliderRow('Contraste', _liveSettings.contrast, 0.5, 2.0, (v) {
                    _liveSettings.contrast = v;
                    _applyLiveSettingChange();
                  }),
                  // 9. Point Noir
                  _sliderRow('Point noir', _liveSettings.blackPoint, 0.0, 0.4, (v) {
                    _liveSettings.blackPoint = v;
                    _applyLiveSettingChange();
                  }),
                  // 10. Saturation
                  _sliderRow('Saturation', _liveSettings.saturation, 0.0, 2.0, (v) {
                    _liveSettings.saturation = v;
                    _applyLiveSettingChange();
                  }),
                  // 11. Couleurs vives
                  _sliderRow('Couleurs vives', _liveSettings.vibrance, -1.0, 1.0, (v) {
                    _liveSettings.vibrance = v;
                    _applyLiveSettingChange();
                  }),
                  // 12. Température de couleurs
                  _sliderRow('Température de couleurs', _liveSettings.temperature, -1.0, 1.0, (v) {
                    _liveSettings.temperature = v;
                    _applyLiveSettingChange();
                  }),
                  // 13. Netteté
                  _sliderRow('Netteté', _liveSettings.sharpness, 0.0, 1.0, (v) {
                    _liveSettings.sharpness = v;
                    _applyLiveSettingChange();
                  }),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _sliderRow(
    String label,
    double value,
    double min,
    double max,
    ValueChanged<double> onChanged,
  ) {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Row(
          mainAxisAlignment: MainAxisAlignment.spaceBetween,
          children: [
            Text(label, style: CamType.ui(size: 13)),
            Text(value.toStringAsFixed(2), style: CamType.figures(color: EeccCamColors.textSecondary)),
          ],
        ),
        SliderTheme(
          data: SliderTheme.of(context).copyWith(
            trackHeight: 3,
            thumbShape: const RoundSliderThumbShape(enabledThumbRadius: 9),
            activeTrackColor: EeccCamColors.primaryLight,
            inactiveTrackColor: Colors.white24,
            thumbColor: Colors.white,
          ),
          child: Slider(
            value: value.clamp(min, max),
            min: min,
            max: max,
            onChanged: onChanged,
          ),
        ),
      ],
    );
  }

  void _showHighSpeedSettingsModal() {
    showModalBottomSheet(
      context: context,
      backgroundColor: EeccCamColors.surface,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.vertical(top: Radius.circular(16)),
      ),
      builder: (ctx) {
        return StatefulBuilder(
          builder: (context, setModalState) {
            return SafeArea(
              child: Padding(
                padding: const EdgeInsets.symmetric(horizontal: 20, vertical: 16),
                child: SingleChildScrollView(
                  child: Column(
                    mainAxisSize: MainAxisSize.min,
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Row(
                        mainAxisAlignment: MainAxisAlignment.spaceBetween,
                        children: [
                          Text('Qualité de l\'image', style: CamType.ui(size: 18, weight: FontWeight.w700)),
                          IconButton(
                            tooltip: 'Fermer',
                            icon: const Icon(Icons.close, color: Colors.white70),
                            onPressed: () => Navigator.pop(ctx),
                          ),
                        ],
                      ),
                      const Divider(),
                      const SizedBox(height: 12),
                      Text('Définition', style: CamType.ui(size: 13, weight: FontWeight.w700, color: EeccCamColors.textSecondary)),
                      const SizedBox(height: 8),
                      Wrap(
                        spacing: 8,
                        runSpacing: 8,
                        children: [
                          _buildQualityChip('Maximum du capteur', ResolutionPreset.max, setModalState),
                          _buildQualityChip('4K', ResolutionPreset.ultraHigh, setModalState),
                          _buildQualityChip('1080p', ResolutionPreset.veryHigh, setModalState),
                          _buildQualityChip('720p, recommandé', ResolutionPreset.high, setModalState),
                        ],
                      ),
                      const SizedBox(height: 18),
                      Text('Images par seconde', style: CamType.ui(size: 13, weight: FontWeight.w700, color: EeccCamColors.textSecondary)),
                      const SizedBox(height: 8),
                      Wrap(
                        spacing: 8,
                        runSpacing: 8,
                        children: [
                          _buildFpsChip(30, '30, recommandé', setModalState),
                          _buildFpsChip(25, '25', setModalState),
                          _buildFpsChip(15, '15, Wi-Fi faible', setModalState),
                        ],
                      ),
                      const SizedBox(height: 16),
                      SwitchListTile(
                        contentPadding: EdgeInsets.zero,
                        title: Text('Grille de cadrage', style: CamType.ui(size: 15, weight: FontWeight.w700)),
                        subtitle: Text('Lignes des tiers pour bien placer l\'orateur', style: CamType.caption()),
                        value: _showRuleOfThirds,
                        activeColor: EeccCamColors.accent,
                        onChanged: (val) {
                          setModalState(() => _showRuleOfThirds = val);
                          setState(() => _showRuleOfThirds = val);
                        },
                      ),
                      SwitchListTile(
                        contentPadding: EdgeInsets.zero,
                        title: Text('Retourner l\'image', style: CamType.ui(size: 15, weight: FontWeight.w700)),
                        subtitle: Text('Si le téléphone est fixé tête en bas sur le support', style: CamType.caption()),
                        value: _isFlipped180,
                        activeColor: EeccCamColors.accent,
                        onChanged: (val) {
                          setModalState(() => _isFlipped180 = val);
                          setState(() => _isFlipped180 = val);
                        },
                      ),
                    ],
                  ),
                ),
              ),
            );
          },
        );
      },
    );
  }

  Widget _buildQualityChip(String label, ResolutionPreset preset, StateSetter setModalState) {
    final isSelected = _currentResolution == preset;
    return ChoiceChip(
      label: Text(label, style: CamType.ui(size: 13, weight: FontWeight.w700, color: isSelected ? Colors.white : EeccCamColors.textSecondary)),
      selected: isSelected,
      selectedColor: EeccCamColors.accent,
      backgroundColor: EeccCamColors.surfaceLight,
      onSelected: (selected) {
        if (selected) {
          setModalState(() => _currentResolution = preset);
          setState(() => _currentResolution = preset);
          // Nouvelle définition : on redonne sa chance à l'encodeur H.264.
          _h264Failed = false;
          if (_availableCameras.isNotEmpty) {
            _setupCameraController(_availableCameras[_selectedCameraIndex]);
          }
        }
      },
    );
  }

  Widget _buildFpsChip(int fps, String label, StateSetter setModalState) {
    final isSelected = _targetFps == fps;
    return ChoiceChip(
      label: Text(label, style: CamType.ui(size: 13, weight: FontWeight.w700, color: isSelected ? Colors.white : EeccCamColors.textSecondary)),
      selected: isSelected,
      // Le rouge est réservé à « à l'antenne » : la sélection reste bleue.
      selectedColor: EeccCamColors.accent,
      backgroundColor: EeccCamColors.surfaceLight,
      onSelected: (selected) {
        if (selected) {
          setModalState(() => _targetFps = fps);
          setState(() => _targetFps = fps);
        }
      },
    );
  }

  Widget _buildActionButton({
    required IconData icon,
    required String label,
    required bool isActive,
    required VoidCallback onTap,
  }) {
    return Semantics(
      button: true,
      label: label,
      child: GestureDetector(
        onTap: onTap,
        child: Container(
          width: 64,
          height: 60,
          decoration: BoxDecoration(
            color: isActive ? EeccCamColors.accent : EeccCamColors.surface.withOpacity(0.88),
            borderRadius: BorderRadius.circular(16),
            border: Border.all(color: isActive ? EeccCamColors.accent : EeccCamColors.border),
          ),
          child: Column(
            mainAxisAlignment: MainAxisAlignment.center,
            children: [
              Icon(icon, color: Colors.white, size: 22),
              const SizedBox(height: 3),
              Text(label, style: CamType.ui(size: 11, weight: FontWeight.w700)),
            ],
          ),
        ),
      ),
    );
  }
}

class _RuleOfThirdsPainter extends CustomPainter {
  @override
  void paint(Canvas canvas, Size size) {
    final paint = Paint()
      ..color = Colors.white.withOpacity(0.2)
      ..strokeWidth = 1.0;

    canvas.drawLine(Offset(size.width / 3, 0), Offset(size.width / 3, size.height), paint);
    canvas.drawLine(Offset(size.width * 2 / 3, 0), Offset(size.width * 2 / 3, size.height), paint);
    canvas.drawLine(Offset(0, size.height / 3), Offset(size.width, size.height / 3), paint);
    canvas.drawLine(Offset(0, size.height * 2 / 3), Offset(size.width, size.height * 2 / 3), paint);
  }

  @override
  bool shouldRepaint(covariant CustomPainter oldDelegate) => false;
}
