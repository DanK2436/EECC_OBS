import 'dart:async';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:video_player/video_player.dart';
import 'package:chewie/chewie.dart';
import 'package:url_launcher/url_launcher.dart';
import '../../constants/colors.dart';
import '../../constants/typography.dart';
import '../shared/live_ring.dart';
import 'fullscreen_player.dart';
import '../../models/event_model.dart';
import '../../models/replay_model.dart';
import '../../services/content_engagement_service.dart';
import '../../services/supabase_service.dart';
import '../shared/content_engagement_panel.dart';

/// Écran Culte en Direct et Replays.
/// S'appuie uniquement sur `studio_live` pour savoir si un direct réel est actif.
class LiveScreen extends StatefulWidget {
  const LiveScreen({super.key});

  @override
  State<LiveScreen> createState() => _LiveScreenState();
}

class _LiveScreenState extends State<LiveScreen> with SingleTickerProviderStateMixin {
  late TabController _tabController;
  final EeccDataService _dataService = EeccDataService();
  final ContentEngagementService _engagement = ContentEngagementService();

  ChurchEvent? _currentEvent;
  List<ReplayItem> _replays = [];
  bool _isLoading = true;

  VideoPlayerController? _videoPlayerController;
  ChewieController? _chewieController;
  bool _isVideoPlayerInitialized = false;
  String? _videoErrorMessage;
  String? _studioFrameUrl;
  Timer? _liveRefreshTimer;
  void Function()? _stopCaption;

  // Robustesse du direct : URL en cours, chien de garde et reconnexion automatique.
  String? _playingUrl;
  bool _opening = false;
  bool _pausedForFullscreen = false;
  int _offlineVotes = 0;
  int _retryAttempt = 0;
  Timer? _watchdog;
  Timer? _retryTimer;
  Duration _lastPosition = Duration.zero;
  DateTime _lastProgressAt = DateTime.now();

  @override
  void initState() {
    super.initState();
    _tabController = TabController(length: 3, vsync: this);
    _loadDataAndStream();
    _stopCaption = _dataService.watchLiveCaption(_applyCaption);
    _liveRefreshTimer = Timer.periodic(const Duration(seconds: 5), (_) {
      if (mounted) _pollSupabaseStatus();
    });
    _watchdog = Timer.periodic(const Duration(seconds: 2), (_) => _checkPlayerHealth());
  }

  @override
  void dispose() {
    _stopCaption?.call();
    _liveRefreshTimer?.cancel();
    _watchdog?.cancel();
    _retryTimer?.cancel();
    _tabController.dispose();
    _disposeVideoControllers();
    super.dispose();
  }

  void _disposeVideoControllers() {
    _retryTimer?.cancel();
    _videoPlayerController?.removeListener(_onVideoValue);
    _chewieController?.dispose();
    _videoPlayerController?.dispose();
    _chewieController = null;
    _videoPlayerController = null;
    _isVideoPlayerInitialized = false;
    _studioFrameUrl = null;
    _playingUrl = null;
  }

  bool _isLiveEvent(ChurchEvent? event) =>
      event != null &&
      event.status == 'live' &&
      event.liveStreamUrl != null &&
      event.liveStreamUrl!.isNotEmpty;

  /// Applique un nouvel état reçu de Supabase sans jamais relancer le lecteur
  /// pour un simple changement de titre, d'orateur ou de thème.
  void _applyEvent(ChurchEvent event, {required bool authoritative}) {
    final wasLive = _isLiveEvent(_currentEvent);
    final nowLive = _isLiveEvent(event);

    if (wasLive && !nowLive && !authoritative) {
      // Un seul relevé « hors direct » peut venir d'un raté réseau : on attend une confirmation.
      _offlineVotes++;
      if (_offlineVotes < 2) return;
    }
    _offlineVotes = 0;

    setState(() => _currentEvent = event);

    if (nowLive) {
      final url = event.liveStreamUrl!;
      if (url != _playingUrl) {
        if (!wasLive) _engagement.recordView('live', event.id, event.title);
        _initLiveVideoPlayer(url);
      }
    } else if (wasLive || _playingUrl != null) {
      setState(() {
        _disposeVideoControllers();
        _videoErrorMessage = null;
      });
    }
  }

  Future<void> _pollSupabaseStatus() async {
    try {
      final event = await _dataService.getCurrentOrNextEvent(strict: true);
      if (!mounted) return;
      _applyEvent(event, authoritative: false);
    } catch (_) {
      // Connexion momentanément perdue : on garde le direct tel quel.
    }
  }

  void _applyCaption(Map<String, dynamic> row) {
    if (!mounted) return;
    final isLive = row['is_live'] == true;
    final playbackUrl = row['playback_url'] as String?;
    final title = (row['title'] as String?) ?? '';
    final speaker = row['speaker'] as String?;
    final theme = row['theme'] as String?;
    final current = _currentEvent;
    final live = isLive && playbackUrl != null && playbackUrl.isNotEmpty;

    _applyEvent(
      ChurchEvent(
        id: live ? 'studio-live' : (current?.id ?? 'studio-live'),
        title: title.isNotEmpty ? title : (current?.title ?? 'Culte'),
        description: current?.description,
        startTime: current?.startTime ?? DateTime.now(),
        status: live ? 'live' : 'scheduled',
        liveStreamUrl: live ? playbackUrl : null,
        speaker: (speaker != null && speaker.isNotEmpty) ? speaker : current?.speaker,
        theme: (theme != null && theme.isNotEmpty) ? theme : current?.theme,
      ),
      // Le message temps réel vient directement de la régie : il fait foi.
      authoritative: true,
    );
  }

  Future<void> _loadDataAndStream() async {
    setState(() => _isLoading = true);
    try {
      final event = await _dataService.getCurrentOrNextEvent();
      final replays = await _dataService.getReplaysCatalog();

      if (mounted) {
        setState(() {
          _replays = replays;
          _isLoading = false;
        });
        _applyEvent(event, authoritative: true);
      }
    } catch (_) {
      if (mounted) setState(() => _isLoading = false);
    }
  }

  /// Bouton « Actualiser » / « Réessayer » : reconnexion franche au direct.
  Future<void> _reconnectNow() async {
    final url = _currentEvent?.liveStreamUrl;
    if (_isLiveEvent(_currentEvent) && url != null) {
      _retryAttempt = 0;
      await _initLiveVideoPlayer(url, force: true);
    } else {
      await _loadDataAndStream();
    }
  }

  void _onVideoValue() {
    final value = _videoPlayerController?.value;
    if (value == null) return;
    if (value.position != _lastPosition) {
      _lastPosition = value.position;
      _lastProgressAt = DateTime.now();
      _retryAttempt = 0;
    }
    if (value.hasError) _scheduleReconnect();
  }

  /// Chien de garde : relance le direct s'il est en erreur ou figé depuis trop longtemps.
  void _checkPlayerHealth() {
    if (!mounted || _opening || _pausedForFullscreen) return;
    final controller = _videoPlayerController;
    final url = _playingUrl;
    if (controller == null || url == null || !_isLiveEvent(_currentEvent)) return;
    final value = controller.value;
    if (value.hasError) {
      _scheduleReconnect();
      return;
    }
    // L'utilisateur a mis en pause : ce n'est pas une panne.
    if (value.isInitialized && !value.isPlaying && !value.isBuffering) {
      _lastProgressAt = DateTime.now();
      return;
    }
    if (DateTime.now().difference(_lastProgressAt) > const Duration(seconds: 12)) {
      _lastProgressAt = DateTime.now();
      _scheduleReconnect();
    }
  }

  void _scheduleReconnect() {
    if (_retryTimer?.isActive == true || _opening) return;
    final url = _currentEvent?.liveStreamUrl;
    if (url == null || !_isLiveEvent(_currentEvent)) return;
    // 1 s, 2 s, 4 s… jusqu'à 10 s entre deux essais.
    const steps = [1, 2, 4, 8, 10];
    final delay = Duration(seconds: steps[_retryAttempt.clamp(0, steps.length - 1).toInt()]);
    _retryAttempt++;
    if (mounted) {
      setState(() => _videoErrorMessage = 'Reconnexion au direct…');
    }
    _retryTimer = Timer(delay, () {
      if (mounted && _isLiveEvent(_currentEvent)) {
        _initLiveVideoPlayer(_currentEvent!.liveStreamUrl!, force: true);
      }
    });
  }

  Future<void> _initLiveVideoPlayer(String streamUrl, {bool force = false}) async {
    if (_opening) return;
    if (!force && streamUrl == _playingUrl && _videoPlayerController != null) return;

    if (_isStudioJpeg(streamUrl)) {
      _disposeVideoControllers();
      if (mounted) {
        setState(() {
          _playingUrl = streamUrl;
          _studioFrameUrl = _studioFrameEndpoint(streamUrl);
          _videoErrorMessage = null;
        });
      }
      return;
    }

    _opening = true;
    _studioFrameUrl = null;
    final previousChewie = _chewieController;
    final previousVideo = _videoPlayerController;
    previousVideo?.removeListener(_onVideoValue);
    _chewieController = null;
    _videoPlayerController = null;
    _playingUrl = streamUrl;
    if (mounted) setState(() => _isVideoPlayerInitialized = false);
    previousChewie?.dispose();
    await previousVideo?.dispose();

    final uri = Uri.parse(streamUrl);
    final controller = VideoPlayerController.networkUrl(
      uri,
      formatHint: streamUrl.toLowerCase().contains('.m3u8') ? VideoFormat.hls : null,
      videoPlayerOptions: VideoPlayerOptions(mixWithOthers: false),
    );
    try {
      await controller.initialize();
      if (!mounted || _playingUrl != streamUrl) {
        await controller.dispose();
        return;
      }
      controller.addListener(_onVideoValue);
      _lastPosition = Duration.zero;
      _lastProgressAt = DateTime.now();

      _videoPlayerController = controller;
      _chewieController = ChewieController(
        videoPlayerController: controller,
        autoPlay: true,
        looping: false,
        isLive: true,
        aspectRatio: controller.value.aspectRatio == 0 ? 16 / 9 : controller.value.aspectRatio,
        // Le plein écran de Chewie réutilise ce même lecteur : pas de second flux à charger.
        allowFullScreen: true,
        allowMuting: true,
        allowPlaybackSpeedChanging: false,
        showControls: true,
        deviceOrientationsOnEnterFullScreen: const [
          DeviceOrientation.landscapeLeft,
          DeviceOrientation.landscapeRight,
        ],
        deviceOrientationsAfterFullScreen: const [
          DeviceOrientation.portraitUp,
        ],
        materialProgressColors: ChewieProgressColors(
          playedColor: EeccColors.liveRed,
          handleColor: EeccColors.liveRed,
          backgroundColor: EeccColors.border,
          bufferedColor: EeccColors.slate,
        ),
      );

      setState(() {
        _isVideoPlayerInitialized = true;
        _videoErrorMessage = null;
      });
    } catch (e) {
      await controller.dispose();
      if (mounted) {
        setState(() {
          _isVideoPlayerInitialized = false;
          _videoErrorMessage = 'Le flux vidéo se charge ou la diffusion vient de démarrer.';
        });
      }
      // Le premier segment n'est peut-être pas encore en ligne : nouvel essai automatique.
      _opening = false;
      _scheduleReconnect();
      return;
    } finally {
      _opening = false;
    }
  }

  Future<void> _openPlatformReplay(ReplayItem replay) async {
    final uri = Uri.parse(replay.url);
    if (await canLaunchUrl(uri)) {
      await launchUrl(uri, mode: LaunchMode.externalApplication);
    } else if (mounted) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          content: Text('Impossible d\'ouvrir le lien : ${replay.url}'),
          backgroundColor: EeccColors.danger,
        ),
      );
    }
  }

  @override
  Widget build(BuildContext context) {
    final isLive = _currentEvent?.status == 'live';
    final event = _currentEvent;

    return Scaffold(
      backgroundColor: EeccColors.background,
      appBar: AppBar(
        title: const Text('Direct'),
        actions: [
          if (event != null)
            IconButton(
              tooltip: 'Partager le culte',
              icon: const Icon(Icons.share_rounded, color: EeccColors.primary),
              onPressed: () => _engagement.shareContent(
                contentType: 'live',
                contentId: event.id,
                title: event.title,
                subtitle: event.speaker,
              ),
            ),
          IconButton(
            tooltip: isLive ? 'Reconnecter le direct' : 'Vérifier si le culte a commencé',
            icon: const Icon(Icons.refresh_rounded, color: EeccColors.textSecondary),
            onPressed: _reconnectNow,
          ),
        ],
      ),
      body: _isLoading
          ? const Center(child: CircularProgressIndicator(color: EeccColors.primary))
          : Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                AspectRatio(
                  aspectRatio: 16 / 9,
                  child: Stack(
                    children: [
                      Positioned.fill(child: _buildVideoArea(event, isLive)),
                      if (isLive)
                        Positioned(
                          right: 8,
                          bottom: 8,
                          child: Row(
                            children: [
                              _fullButton(Icons.stay_current_landscape, false),
                              const SizedBox(width: 8),
                              _fullButton(Icons.stay_current_portrait, true),
                            ],
                          ),
                        ),
                    ],
                  ),
                ),
                // Le filet rouge de l'anneau prolonge l'image tant que le culte est à l'antenne.
                Container(height: 3, color: isLive ? EeccColors.liveRed : EeccColors.border),

                Container(
                  color: EeccColors.surface,
                  padding: const EdgeInsets.fromLTRB(16, 14, 16, 14),
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      LiveStatusLabel(isLive: isLive, offLabel: 'Pas de culte en direct'),
                      const SizedBox(height: 6),
                      Text(
                        event?.title ?? 'Culte EECC',
                        style: EeccType.ui(size: 18, weight: FontWeight.w700, height: 1.3),
                        maxLines: 2,
                        overflow: TextOverflow.ellipsis,
                      ),
                    ],
                  ),
                ),

                TabBar(
                  controller: _tabController,
                  tabs: const [
                    Tab(text: 'À propos'),
                    Tab(text: 'Commentaires'),
                    Tab(text: 'Replays'),
                  ],
                ),

                Expanded(
                  child: TabBarView(
                    controller: _tabController,
                    children: [
                      _buildEventDetailsTab(event),
                      ContentCommentsPanel(
                        contentType: 'live',
                        contentId: event?.id ?? 'studio-live',
                        contentTitle: event?.title ?? 'Culte en direct EECC',
                      ),
                      _buildReplaysTab(),
                    ],
                  ),
                ),
              ],
            ),
    );
  }

  Widget _buildEventDetailsTab(ChurchEvent? event) {
    if (event == null) return const SizedBox();

    Widget fact(IconData icon, String label, String value) => Padding(
          padding: const EdgeInsets.symmetric(vertical: 10),
          child: Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Icon(icon, size: 20, color: EeccColors.primary),
              const SizedBox(width: 12),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(label, style: EeccType.caption()),
                    const SizedBox(height: 2),
                    Text(value, style: EeccType.ui(size: 15, weight: FontWeight.w700)),
                  ],
                ),
              ),
            ],
          ),
        );

    final description = (event.description ?? '').trim();
    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
      children: [
        if ((event.speaker ?? '').isNotEmpty) fact(Icons.person_rounded, 'Prédicateur', event.speaker!),
        if ((event.theme ?? '').isNotEmpty) fact(Icons.bookmark_rounded, 'Thème', event.theme!),
        if ((event.bibleReference ?? '').isNotEmpty)
          Padding(
            padding: const EdgeInsets.symmetric(vertical: 10),
            child: Row(
              children: [
                const Icon(Icons.menu_book_rounded, size: 20, color: EeccColors.goldLiturgical),
                const SizedBox(width: 12),
                Text(event.bibleReference!, style: EeccType.scripture(size: 16, weight: FontWeight.w700)),
              ],
            ),
          ),
        if (description.isNotEmpty) ...[
          const Divider(height: 24),
          Text(description, style: EeccType.body().copyWith(color: EeccColors.textSecondary)),
        ],
      ],
    );
  }

  Widget _buildReplaysTab() {
    if (_replays.isEmpty) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Text(
            'Les cultes passés apparaîtront ici après leur diffusion.',
            textAlign: TextAlign.center,
            style: EeccType.caption(),
          ),
        ),
      );
    }

    return ListView.separated(
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
      itemCount: _replays.length,
      separatorBuilder: (_, __) => const Divider(),
      itemBuilder: (context, index) {
        final replay = _replays[index];
        final platform = replay.platform.toLowerCase();
        final (color, label) = switch (platform) {
          'youtube' => (const Color(0xFFFF0000), 'YouTube'),
          'facebook' => (const Color(0xFF1877F2), 'Facebook'),
          'tiktok' => (Colors.black, 'TikTok'),
          _ => (EeccColors.primary, replay.platform.isEmpty ? 'Replay' : replay.platform),
        };
        final meta = [
          label,
          if ((replay.speaker ?? '').isNotEmpty) replay.speaker!,
          if ((replay.durationText ?? '').isNotEmpty) replay.durationText!,
        ].join(', ');

        return ListTile(
          contentPadding: EdgeInsets.zero,
          leading: Container(
            width: 44,
            height: 44,
            decoration: BoxDecoration(color: color, borderRadius: BorderRadius.circular(10)),
            child: const Icon(Icons.play_arrow_rounded, color: Colors.white),
          ),
          title: Text(replay.title, maxLines: 2, overflow: TextOverflow.ellipsis),
          subtitle: Text(meta, maxLines: 1, overflow: TextOverflow.ellipsis),
          trailing: const Icon(Icons.open_in_new_rounded, size: 18, color: EeccColors.textMuted),
          onTap: () => _openPlatformReplay(replay),
        );
      },
    );
  }

  Widget _buildVideoArea(ChurchEvent? event, bool isLive) {
    if (!isLive) {
      return ColoredBox(
        color: EeccColors.primaryDark,
        child: Center(
          child: Padding(
            padding: const EdgeInsets.all(20),
            child: Column(
              mainAxisAlignment: MainAxisAlignment.center,
              children: [
                Image.asset('assets/images/logo_official.png', width: 56, height: 56),
                const SizedBox(height: 12),
                Text(
                  'Le culte n\'a pas encore commencé',
                  textAlign: TextAlign.center,
                  style: EeccType.ui(size: 15, weight: FontWeight.w700, color: Colors.white),
                ),
                const SizedBox(height: 4),
                Text(
                  'Il s\'affichera ici tout seul dès que la régie lancera le direct.',
                  textAlign: TextAlign.center,
                  style: EeccType.ui(size: 13, color: Colors.white70),
                ),
              ],
            ),
          ),
        ),
      );
    }

    if (_studioFrameUrl != null) {
      return StudioProgramView(frameUrl: _studioFrameUrl!);
    }

    if (_isVideoPlayerInitialized && _chewieController != null) {
      return ColoredBox(color: Colors.black, child: Chewie(controller: _chewieController!));
    }

    return ColoredBox(
      color: EeccColors.primaryDark,
      child: Center(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(
            mainAxisAlignment: MainAxisAlignment.center,
            children: [
              const SizedBox(
                width: 28,
                height: 28,
                child: CircularProgressIndicator(color: Colors.white, strokeWidth: 3),
              ),
              const SizedBox(height: 12),
              Text(
                _videoErrorMessage ?? 'Connexion au direct…',
                textAlign: TextAlign.center,
                style: EeccType.ui(size: 13, color: Colors.white),
              ),
              const SizedBox(height: 8),
              if (event?.liveStreamUrl != null)
                TextButton.icon(
                  style: TextButton.styleFrom(foregroundColor: Colors.white),
                  icon: const Icon(Icons.refresh_rounded, size: 18),
                  label: const Text('Réessayer'),
                  onPressed: _reconnectNow,
                ),
            ],
          ),
        ),
      ),
    );
  }

  Widget _fullButton(IconData icon, bool vertical) {
    final url = _currentEvent?.liveStreamUrl;
    final ready = url != null && url.isNotEmpty && _currentEvent?.status == 'live';
    return Material(
      color: Colors.black54,
      borderRadius: BorderRadius.circular(8),
      child: IconButton(
        tooltip: vertical ? 'Plein écran vertical' : 'Plein écran horizontal',
        onPressed: ready
            ? () async {
                final jpeg = _isStudioJpeg(url);
                // Un seul flux à la fois : le lecteur intégré se met en pause pendant le plein écran
                // (deux flux en parallèle saturaient la connexion et faisaient couper le direct).
                _pausedForFullscreen = true;
                await _videoPlayerController?.pause();
                if (!mounted) return;
                await openProgramFullscreen(
                  context,
                  videoUrl: jpeg ? null : url,
                  frameUrl: jpeg ? _studioFrameEndpoint(url) : null,
                  vertical: vertical,
                );
                _pausedForFullscreen = false;
                // Au retour, on rejoint le direct en temps réel (pas l'endroit où l'on s'était arrêté).
                if (mounted && _isLiveEvent(_currentEvent) && !jpeg) {
                  _retryAttempt = 0;
                  _initLiveVideoPlayer(_currentEvent!.liveStreamUrl!, force: true);
                }
              }
            : null,
        icon: Icon(icon, color: Colors.white, size: 20),
      ),
    );
  }

  bool _isStudioJpeg(String url) =>
      url.contains('/live/stream') || url.contains('/live/frame.jpg');

  String _studioFrameEndpoint(String url) {
    final bare = url.split('?').first;
    if (bare.endsWith('/live/frame.jpg')) return bare;
    return bare.replaceFirst('/live/stream', '/live/frame.jpg');
  }
}

class StudioProgramView extends StatefulWidget {
  const StudioProgramView({super.key, required this.frameUrl});
  final String frameUrl;

  @override
  State<StudioProgramView> createState() => _StudioProgramViewState();
}

class _StudioProgramViewState extends State<StudioProgramView> {
  Timer? _timer;
  int _tick = 0;

  @override
  void initState() {
    super.initState();
    _timer = Timer.periodic(const Duration(milliseconds: 200), (_) {
      if (mounted) setState(() => _tick++);
    });
  }

  @override
  void dispose() {
    _timer?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final separator = widget.frameUrl.contains('?') ? '&' : '?';
    return ColoredBox(
      color: const Color(0xFF0F172A),
      child: Image.network(
        '${widget.frameUrl}${separator}t=$_tick',
        gaplessPlayback: true,
        fit: BoxFit.contain,
        errorBuilder: (_, __, ___) => const Center(
          child: Text(
            'EECC Studio est en direct, connexion au flux en cours…',
            textAlign: TextAlign.center,
            style: TextStyle(color: Colors.white70),
          ),
        ),
      ),
    );
  }
}
