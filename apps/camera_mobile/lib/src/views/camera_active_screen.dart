import 'dart:async';
import 'dart:io';
import 'dart:typed_data';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:camera/camera.dart';
import '../constants/colors.dart';
import '../models/live_camera_settings.dart';
import '../models/session_config.dart';
import '../pairing/studio_link_phase.dart';
import '../services/router_supabase_sync_service.dart';
import '../services/studio_connection_service.dart';
import '../services/webrtc_camera_stream_service.dart';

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
  WebrtcCameraStreamService? _webrtcService;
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

  // Configuration Haute Performance (1080p continu à 30-60 FPS sans saturation)
  ResolutionPreset _currentResolution = ResolutionPreset.high;
  int _targetFps = 60;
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
    _webrtcService?.dispose();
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
      onWebRtcAnswerReceived: (sdp) => _webrtcService?.handleRemoteAnswer(sdp),
      onIceCandidateReceived: (cand, sdpMid, mline) => _webrtcService?.handleRemoteIceCandidate(cand, sdpMid, mline),
    );

    _webrtcService = WebrtcCameraStreamService(
      config: widget.config,
      signalingService: _connectionService,
      onMetricsUpdated: (fps, bitrate) {
        if (mounted) {
          setState(() {
            _measuredFps = fps;
            _measuredBitrate = bitrate;
          });
        }
      },
      onError: (err) {
        debugPrint('WebRTC Notice: $err');
      },
    );
    _webrtcService?.initialize();

    _connectionService.setResolution(_getResolutionLabel(_currentResolution));
    _connectionService.connect();
  }

  Future<void> _keepAwake(bool on) async {
    try {
      await _device.invokeMethod('keepAwake', {'on': on});
    } catch (_) {}
  }

  Future<void> _startContinuousStreaming() async {
    _isStreamingFrames = true;
    _webrtcService?.startStream(
      resolution: _getResolutionLabel(_currentResolution),
      targetFps: _targetFps,
      maxBitrateKbps: 50000,
      isFrontCamera: _selectedCameraIndex == 1,
      enableAudio: !_liveSettings.isMuted,
    );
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
  }

  Future<void> _onSensorFrame(CameraImage image) async {
    if (!_isStreamingFrames || !_isConnected || _isCapturing) return;
    _isCapturing = true;
    try {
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
          'quality': 80,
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
    _connectionService.sendCameraSettings(_liveSettings.toJson());
    setState(() {});
  }

  String _getResolutionLabel(ResolutionPreset preset) {
    switch (preset) {
      case ResolutionPreset.max:
        return '16K HD (Plein Capteur)';
      case ResolutionPreset.ultraHigh:
        return '4K UHD (2160p)';
      case ResolutionPreset.veryHigh:
        return '1080p FHD Pro';
      case ResolutionPreset.high:
        return '1080p FHD';
      case ResolutionPreset.medium:
        return '720p HD';
      case ResolutionPreset.low:
        return '480p SD';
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
    if (_phase != StudioLinkPhase.connected) return 'STANDBY';
    switch (_tally) {
      case TallyState.program:
        return 'ANTENNE (LIVE)';
      case TallyState.preview:
        return 'PRÉVISUALISATION';
      case TallyState.standby:
        return 'EN ATTENTE';
    }
  }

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
                  style: const TextStyle(color: EeccCamColors.tallyProgram, fontSize: 16),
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

          // 2. CADRE TALLY
          Positioned.fill(
            child: IgnorePointer(
              child: Container(
                decoration: BoxDecoration(
                  border: Border.all(
                    color: tallyColor,
                    width: _tally == TallyState.program ? 6 : 3,
                  ),
                ),
              ),
            ),
          ),

          // 3. BARRE TALLY SUPÉRIEURE
          SafeArea(
            child: Align(
              alignment: Alignment.topCenter,
              child: Container(
                margin: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
                padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 7),
                decoration: BoxDecoration(
                  color: tallyColor,
                  borderRadius: BorderRadius.circular(20),
                ),
                child: Row(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    const CircleAvatar(radius: 5, backgroundColor: Colors.white),
                    const SizedBox(width: 8),
                    Text(
                      _getTallyLabel(),
                      style: const TextStyle(color: Colors.white, fontWeight: FontWeight.w900, fontSize: 12, letterSpacing: 1),
                    ),
                    const SizedBox(width: 10),
                    if (_supabaseSynced)
                      Container(
                        padding: const EdgeInsets.symmetric(horizontal: 7, vertical: 2),
                        decoration: BoxDecoration(color: Colors.black38, borderRadius: BorderRadius.circular(10)),
                        child: const Text('Routeur + Supabase', style: TextStyle(color: Color(0xFF7DD3FC), fontSize: 10, fontWeight: FontWeight.bold)),
                      ),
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
                      label: 'Bascule',
                      isActive: false,
                      onTap: _switchCamera,
                    ),
                    const SizedBox(height: 10),
                    _buildActionButton(
                      icon: Icons.speed_rounded,
                      label: '16K/300',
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
                                  ? '${StudioLinkLabels.connected}${_activeSlotName.isEmpty ? '' : ' · $_activeSlotName'}'
                                  : '${StudioLinkLabels.badge(_phase)}${_linkMessage == null ? '' : ' — $_linkMessage'}',
                              style: TextStyle(
                                color: _phase == StudioLinkPhase.connected ? Colors.white : Colors.white70,
                                fontSize: 12,
                                fontWeight: FontWeight.bold,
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
                            child: const Text('Déverrouiller', style: TextStyle(color: Colors.amber)),
                          ),
                        Text(
                          _measuredFps > 0 ? '$_measuredFps / $_targetFps FPS' : '$_targetFps FPS cible',
                          style: const TextStyle(color: EeccCamColors.telemetryGauge, fontSize: 12, fontWeight: FontWeight.bold),
                        ),
                        const SizedBox(width: 12),
                        Text(
                          _measuredBitrate > 0 ? '$_measuredBitrate kbps' : 'débit actif',
                          style: const TextStyle(color: EeccCamColors.telemetryGauge, fontSize: 12, fontWeight: FontWeight.bold),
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
      color: const Color(0xE6111827),
      borderRadius: BorderRadius.circular(16),
      child: Container(
        decoration: BoxDecoration(
          borderRadius: BorderRadius.circular(16),
          border: Border.all(color: const Color(0xFF38BDF8), width: 1),
        ),
        child: Column(
          children: [
            Padding(
              padding: const EdgeInsets.fromLTRB(14, 10, 6, 6),
              child: Row(
                children: [
                  const Icon(Icons.tune_rounded, color: Color(0xFF38BDF8), size: 18),
                  const SizedBox(width: 8),
                  const Expanded(
                    child: Text(
                      'Paramètres Live (Sans coupure)',
                      style: TextStyle(color: Colors.white, fontWeight: FontWeight.bold, fontSize: 13),
                    ),
                  ),
                  TextButton(
                    onPressed: () {
                      _liveSettings.reset();
                      _applyLiveSettingChange(applyExposure: true);
                      _syncSupabaseNow();
                    },
                    child: const Text('Reset', style: TextStyle(color: Color(0xFF7DD3FC), fontSize: 12)),
                  ),
                  IconButton(
                    icon: const Icon(Icons.close, color: Colors.white70, size: 20),
                    onPressed: () {
                      _syncSupabaseNow();
                      setState(() => _showSettingsPanel = false);
                    },
                  ),
                ],
              ),
            ),
            const Divider(height: 1, color: Colors.white24),
            Expanded(
              child: ListView(
                padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 8),
                children: [
                  // 3. Couper le son
                  SwitchListTile(
                    dense: true,
                    contentPadding: EdgeInsets.zero,
                    title: const Text('Couper le son', style: TextStyle(color: Colors.white, fontSize: 13, fontWeight: FontWeight.w600)),
                    value: _liveSettings.isMuted,
                    activeColor: EeccCamColors.tallyProgram,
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
                  _sliderRow('Point Noir', _liveSettings.blackPoint, 0.0, 0.4, (v) {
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
            Text(label, style: const TextStyle(color: Colors.white, fontSize: 12, fontWeight: FontWeight.w500)),
            Text(value.toStringAsFixed(2), style: const TextStyle(color: Color(0xFF7DD3FC), fontSize: 11, fontFamily: 'monospace')),
          ],
        ),
        SliderTheme(
          data: SliderTheme.of(context).copyWith(
            trackHeight: 2.5,
            thumbShape: const RoundSliderThumbShape(enabledThumbRadius: 7),
            activeTrackColor: const Color(0xFF38BDF8),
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
      backgroundColor: const Color(0xFF18181B),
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
                          const Text(
                            'Configuration Haute Fidélité & Cadence',
                            style: TextStyle(color: Colors.white, fontSize: 16, fontWeight: FontWeight.bold),
                          ),
                          IconButton(
                            icon: const Icon(Icons.close, color: Colors.white70),
                            onPressed: () => Navigator.pop(ctx),
                          ),
                        ],
                      ),
                      const Divider(color: Colors.white24),
                      const SizedBox(height: 8),
                      const Text('Résolution de capture :', style: TextStyle(color: Colors.white70, fontSize: 12)),
                      const SizedBox(height: 6),
                      Wrap(
                        spacing: 8,
                        children: [
                          _buildQualityChip('16K HD (Plein Capteur)', ResolutionPreset.max, setModalState),
                          _buildQualityChip('4K UHD', ResolutionPreset.ultraHigh, setModalState),
                          _buildQualityChip('1080p FHD Pro', ResolutionPreset.veryHigh, setModalState),
                          _buildQualityChip('720p HD', ResolutionPreset.medium, setModalState),
                        ],
                      ),
                      const SizedBox(height: 16),
                      const Text('Cadence d\'images par seconde (FPS) :', style: TextStyle(color: Colors.white70, fontSize: 12)),
                      const SizedBox(height: 6),
                      Wrap(
                        spacing: 8,
                        children: [
                          _buildFpsChip(300, '300 FPS (Ultra Vitesse)', setModalState),
                          _buildFpsChip(240, '240 FPS (Slow-Mo)', setModalState),
                          _buildFpsChip(120, '120 FPS', setModalState),
                          _buildFpsChip(60, '60 FPS (Broadcast)', setModalState),
                          _buildFpsChip(30, '30 FPS', setModalState),
                        ],
                      ),
                      const SizedBox(height: 16),
                      SwitchListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('Grille de cadrage (Règle des tiers)', style: TextStyle(color: Colors.white, fontSize: 13)),
                        subtitle: const Text('Aide visuelle pour centrer l\'orateur en culte', style: TextStyle(color: Colors.white60, fontSize: 11)),
                        value: _showRuleOfThirds,
                        activeColor: EeccCamColors.accent,
                        onChanged: (val) {
                          setModalState(() => _showRuleOfThirds = val);
                          setState(() => _showRuleOfThirds = val);
                        },
                      ),
                      SwitchListTile(
                        contentPadding: EdgeInsets.zero,
                        title: const Text('Inverser la caméra à 180° (Tête en bas)', style: TextStyle(color: Colors.white, fontSize: 13)),
                        subtitle: const Text('Corrige l\'image si le smartphone est monté à l\'envers', style: TextStyle(color: Colors.white60, fontSize: 11)),
                        value: _isFlipped180,
                        activeColor: Colors.amber,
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
      label: Text(label, style: TextStyle(color: isSelected ? Colors.white : Colors.white70, fontSize: 11)),
      selected: isSelected,
      selectedColor: EeccCamColors.accent,
      backgroundColor: const Color(0xFF27272A),
      onSelected: (selected) {
        if (selected) {
          setModalState(() => _currentResolution = preset);
          setState(() => _currentResolution = preset);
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
      label: Text(label, style: TextStyle(color: isSelected ? Colors.white : Colors.white70, fontSize: 11)),
      selected: isSelected,
      selectedColor: EeccCamColors.tallyProgram,
      backgroundColor: const Color(0xFF27272A),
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
    return GestureDetector(
      onTap: onTap,
      child: Container(
        width: 54,
        height: 52,
        decoration: BoxDecoration(
          color: isActive ? EeccCamColors.accent : EeccCamColors.surface,
          borderRadius: BorderRadius.circular(16),
          border: Border.all(
            color: isActive ? Colors.white : EeccCamColors.border,
            width: 1.5,
          ),
        ),
        child: Column(
          mainAxisAlignment: MainAxisAlignment.center,
          children: [
            Icon(icon, color: Colors.white, size: 20),
            const SizedBox(height: 2),
            Text(label, style: const TextStyle(color: Colors.white, fontSize: 9, fontWeight: FontWeight.bold)),
          ],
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
