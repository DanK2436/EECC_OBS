import 'package:flutter/material.dart';
import 'package:just_audio/just_audio.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import 'package:url_launcher/url_launcher.dart';
import '../../constants/colors.dart';
import '../../constants/typography.dart';
import '../../models/podcast_model.dart';
import '../../services/content_engagement_service.dart';
import '../../services/supabase_cms_service.dart';
import '../../services/supabase_service.dart';
import '../shared/content_engagement_panel.dart';
import 'gallery_panels.dart';

class MediaLibraryScreen extends StatefulWidget {
  const MediaLibraryScreen({super.key});

  @override
  State<MediaLibraryScreen> createState() => _MediaLibraryScreenState();
}

class _MediaLibraryScreenState extends State<MediaLibraryScreen> {
  final EeccDataService _dataService = EeccDataService();
  final SupabaseCmsService _cmsService = SupabaseCmsService();
  final ContentEngagementService _engagement = ContentEngagementService();
  final AudioPlayer _audioPlayer = AudioPlayer();

  List<PodcastItem> _podcasts = [];
  List<CmsAudioSummary> _audioSummaries = [];
  List<CmsShortVideo> _shortVideos = [];
  List<CmsSermonText> _sermonTexts = [];

  bool _isLoading = true;
  String? _currentlyPlayingId;
  String _currentAudioTitle = '';
  String _currentAudioSpeaker = '';
  bool _isPlaying = false;
  RealtimeChannel? _cmsChannel;

  @override
  void initState() {
    super.initState();
    _audioPlayer.playerStateStream.listen((state) {
      if (!mounted) return;
      if (state.processingState == ProcessingState.completed) {
        setState(() => _isPlaying = false);
      } else {
        setState(() => _isPlaying = state.playing);
      }
    });
    _loadAllContent();
    _cmsChannel = _cmsService.subscribeToCmsChanges(_loadAllContent);
  }

  @override
  void dispose() {
    _cmsChannel?.unsubscribe();
    _audioPlayer.dispose();
    super.dispose();
  }

  Future<void> _loadAllContent() async {
    try {
      final results = await Future.wait([
        _dataService.getPodcasts(),
        _cmsService.getPublishedAudioSummaries(),
        _cmsService.getPublishedShortVideos(),
        _cmsService.getPublishedSermonTexts(),
      ]);

      if (mounted) {
        setState(() {
          _podcasts = results[0] as List<PodcastItem>;
          _audioSummaries = results[1] as List<CmsAudioSummary>;
          _shortVideos = results[2] as List<CmsShortVideo>;
          _sermonTexts = results[3] as List<CmsSermonText>;
          _isLoading = false;
        });
      }
    } catch (_) {
      if (mounted) setState(() => _isLoading = false);
    }
  }

  Future<void> _playOrToggleAudio({
    required String id,
    required String title,
    required String speaker,
    required String audioUrl,
    required String contentType,
  }) async {
    if (_currentlyPlayingId == id) {
      if (_isPlaying) {
        await _audioPlayer.pause();
      } else {
        await _audioPlayer.play();
      }
      return;
    }

    setState(() {
      _currentlyPlayingId = id;
      _currentAudioTitle = title;
      _currentAudioSpeaker = speaker;
    });

    _engagement.recordView(contentType, id, title);

    try {
      await _audioPlayer.setUrl(audioUrl);
      await _audioPlayer.play();
    } catch (_) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(
          const SnackBar(
            content: Text('Impossible de lire cet audio. Vérifiez votre connexion Internet.'),
            backgroundColor: EeccColors.danger,
          ),
        );
      }
    }
  }

  Future<void> _openUrl(String url) async {
    final uri = Uri.parse(url);
    if (await canLaunchUrl(uri)) {
      await launchUrl(uri, mode: LaunchMode.externalApplication);
    }
  }

  @override
  Widget build(BuildContext context) {
    return DefaultTabController(
      length: 6,
      child: Scaffold(
        backgroundColor: EeccColors.background,
        appBar: AppBar(
          title: const Text('Médiathèque'),
          actions: [
            IconButton(
              tooltip: 'Actualiser',
              icon: const Icon(Icons.refresh_rounded, color: EeccColors.textSecondary),
              onPressed: _loadAllContent,
            ),
          ],
          bottom: const TabBar(
            isScrollable: true,
            tabAlignment: TabAlignment.start,
            tabs: [
              Tab(text: 'Podcasts'),
              Tab(text: 'Capsules audio'),
              Tab(text: 'Clips'),
              Tab(text: 'Textes'),
              Tab(text: 'Affiches'),
              Tab(text: 'Galeries'),
            ],
          ),
        ),
        body: Column(
          children: [
            Expanded(
              child: _isLoading
                  ? const Center(child: CircularProgressIndicator(color: EeccColors.primary))
                  : TabBarView(
                      children: [
                        _buildPodcastsTab(),
                        _buildAudioSummariesTab(),
                        _buildShortVideosTab(),
                        _buildSermonTextsTab(),
                        const PostersPanel(),
                        const AlbumsPanel(),
                      ],
                    ),
            ),
            if (_currentlyPlayingId != null) _buildMiniPlayer(),
          ],
        ),
      ),
    );
  }

  Widget _buildPodcastsTab() {
    if (_podcasts.isEmpty) {
      return _emptyState('Aucun podcast publié pour l\'instant.');
    }
    return RefreshIndicator(
      onRefresh: _loadAllContent,
      child: ListView.separated(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
        separatorBuilder: (_, __) => const Divider(),
        itemCount: _podcasts.length,
        itemBuilder: (context, index) {
          final p = _podcasts[index];
          final isCurrent = _currentlyPlayingId == p.id;
          return _mediaCard(
            title: p.title,
            subtitle: '${p.speaker}, ${p.formattedDuration}',
            isCurrent: isCurrent,
            isPlaying: isCurrent && _isPlaying,
            onPlay: () => _playOrToggleAudio(
              id: p.id,
              title: p.title,
              speaker: p.speaker,
              audioUrl: p.audioUrl,
              contentType: 'podcast',
            ),
            onComment: () => ContentCommentsPanel.showSheet(
              context,
              contentType: 'podcast',
              contentId: p.id,
              contentTitle: p.title,
            ),
            onShare: () => _engagement.shareContent(
              contentType: 'podcast',
              contentId: p.id,
              title: p.title,
              subtitle: p.speaker,
            ),
          );
        },
      ),
    );
  }

  Widget _buildAudioSummariesTab() {
    if (_audioSummaries.isEmpty) {
      return _emptyState('Aucune capsule audio publiée pour l\'instant.');
    }
    return RefreshIndicator(
      onRefresh: _loadAllContent,
      child: ListView.separated(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
        separatorBuilder: (_, __) => const Divider(),
        itemCount: _audioSummaries.length,
        itemBuilder: (context, index) {
          final a = _audioSummaries[index];
          final isCurrent = _currentlyPlayingId == a.id;
          return _mediaCard(
            title: a.title,
            subtitle: a.description != null && a.description!.isNotEmpty
                ? '${a.speaker}. ${a.description}'
                : a.speaker,
            isCurrent: isCurrent,
            isPlaying: isCurrent && _isPlaying,
            onPlay: () => _playOrToggleAudio(
              id: a.id,
              title: a.title,
              speaker: a.speaker,
              audioUrl: a.audioUrl,
              contentType: 'audio_summary',
            ),
            onComment: () => ContentCommentsPanel.showSheet(
              context,
              contentType: 'audio_summary',
              contentId: a.id,
              contentTitle: a.title,
            ),
            onShare: () => _engagement.shareContent(
              contentType: 'audio_summary',
              contentId: a.id,
              title: a.title,
              subtitle: a.speaker,
            ),
          );
        },
      ),
    );
  }

  Widget _buildShortVideosTab() {
    if (_shortVideos.isEmpty) {
      return _emptyState('Aucun clip vidéo publié pour l\'instant.');
    }
    return RefreshIndicator(
      onRefresh: _loadAllContent,
      child: ListView.separated(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
        separatorBuilder: (_, __) => const Divider(),
        itemCount: _shortVideos.length,
        itemBuilder: (context, index) {
          final v = _shortVideos[index];
          return ListTile(
              contentPadding: EdgeInsets.zero,
              leading: Container(
                width: 44,
                height: 44,
                decoration: BoxDecoration(color: EeccColors.primary, borderRadius: BorderRadius.circular(10)),
                child: const Icon(Icons.play_arrow_rounded, color: Colors.white),
              ),
              title: Text(v.title, maxLines: 2, overflow: TextOverflow.ellipsis),
              subtitle: Text(v.description ?? v.speaker ?? 'Clip EECC TV', maxLines: 2, overflow: TextOverflow.ellipsis),
              trailing: IconButton(
                tooltip: 'Partager',
                icon: const Icon(Icons.share_rounded, color: EeccColors.textSecondary),
                onPressed: () => _engagement.shareContent(
                  contentType: 'short_video',
                  contentId: v.id,
                  title: v.title,
                  subtitle: v.speaker,
                ),
              ),
              onTap: () {
                _engagement.recordView('short_video', v.id, v.title);
                if (v.videoUrl.isNotEmpty) _openUrl(v.videoUrl);
              },
          );
        },
      ),
    );
  }

  Widget _buildSermonTextsTab() {
    if (_sermonTexts.isEmpty) {
      return _emptyState('Aucun résumé de prédication publié pour l\'instant.');
    }
    return RefreshIndicator(
      onRefresh: _loadAllContent,
      child: ListView.separated(
        padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
        separatorBuilder: (_, __) => const Divider(),
        itemCount: _sermonTexts.length,
        itemBuilder: (context, index) {
          final s = _sermonTexts[index];
          return Padding(
              padding: const EdgeInsets.symmetric(vertical: 12),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(s.title, style: EeccType.ui(size: 18, weight: FontWeight.w700, height: 1.3)),
                  const SizedBox(height: 4),
                  Text(s.speaker, style: EeccType.ui(size: 13, weight: FontWeight.w700, color: EeccColors.primary)),
                  if (s.scriptureRefs != null && s.scriptureRefs!.isNotEmpty) ...[
                    const SizedBox(height: 2),
                    Text(s.scriptureRefs!, style: EeccType.scripture(size: 14, color: EeccColors.goldLiturgical, height: 1.4)),
                  ],
                  const SizedBox(height: 8),
                  Text(s.summary, maxLines: 3, overflow: TextOverflow.ellipsis, style: EeccType.body().copyWith(color: EeccColors.textSecondary)),
                  const SizedBox(height: 10),
                  Row(
                    children: [
                      TextButton.icon(
                        icon: const Icon(Icons.article_outlined, size: 18),
                        label: const Text('Lire en entier'),
                        onPressed: () {
                          _engagement.recordView('sermon_text', s.id, s.title);
                          _openFullTextDialog(s);
                        },
                      ),
                      const Spacer(),
                      IconButton(
                        tooltip: 'Commentaires',
                        icon: const Icon(Icons.comment_outlined, color: EeccColors.textSecondary),
                        onPressed: () => ContentCommentsPanel.showSheet(
                          context,
                          contentType: 'sermon_text',
                          contentId: s.id,
                          contentTitle: s.title,
                        ),
                      ),
                      IconButton(
                        tooltip: 'Partager',
                        icon: const Icon(Icons.share_rounded, color: EeccColors.primary),
                        onPressed: () => _engagement.shareContent(
                          contentType: 'sermon_text',
                          contentId: s.id,
                          title: s.title,
                          subtitle: s.speaker,
                        ),
                      ),
                    ],
                  ),
                ],
              ),
          );
        },
      ),
    );
  }

  void _openFullTextDialog(CmsSermonText sermon) {
    showDialog(
      context: context,
      builder: (_) => AlertDialog(
        title: Text(sermon.title),
        content: SingleChildScrollView(
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            mainAxisSize: MainAxisSize.min,
            children: [
              Text(sermon.speaker, style: EeccType.ui(size: 15, weight: FontWeight.w700, color: EeccColors.primary)),
              if (sermon.scriptureRefs != null && sermon.scriptureRefs!.isNotEmpty) ...[
                const SizedBox(height: 4),
                Text(sermon.scriptureRefs!, style: EeccType.scripture(size: 15, color: EeccColors.goldLiturgical, height: 1.4)),
              ],
              const Divider(height: 16),
              Text(sermon.fullTranscript?.isNotEmpty == true ? sermon.fullTranscript! : sermon.summary, style: EeccType.body().copyWith(height: 1.55)),
            ],
          ),
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context), child: const Text('Fermer')),
        ],
      ),
    );
  }

  /// Une ligne de liste : lecture à gauche, titre, puis commenter / partager en icônes.
  /// L'élément en cours d'écoute passe en bleu d'action.
  Widget _mediaCard({
    required String title,
    required String subtitle,
    required bool isCurrent,
    required bool isPlaying,
    required VoidCallback onPlay,
    required VoidCallback onComment,
    required VoidCallback onShare,
  }) {
    return Padding(
      padding: const EdgeInsets.symmetric(vertical: 8),
      child: Row(
        children: [
          IconButton(
            tooltip: isCurrent && isPlaying ? 'Mettre en pause' : 'Écouter',
            iconSize: 44,
            padding: EdgeInsets.zero,
            icon: Icon(
              isCurrent && isPlaying ? Icons.pause_circle_filled_rounded : Icons.play_circle_fill_rounded,
              color: isCurrent ? EeccColors.primaryLight : EeccColors.primary,
            ),
            onPressed: onPlay,
          ),
          const SizedBox(width: 8),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  title,
                  maxLines: 2,
                  overflow: TextOverflow.ellipsis,
                  style: EeccType.ui(
                    size: 15,
                    weight: FontWeight.w700,
                    color: isCurrent ? EeccColors.primaryLight : EeccColors.textMain,
                  ),
                ),
                const SizedBox(height: 2),
                Text(subtitle, maxLines: 2, overflow: TextOverflow.ellipsis, style: EeccType.caption()),
              ],
            ),
          ),
          IconButton(
            tooltip: 'Commenter',
            icon: const Icon(Icons.comment_outlined, color: EeccColors.textSecondary),
            onPressed: onComment,
          ),
          IconButton(
            tooltip: 'Partager',
            icon: const Icon(Icons.share_rounded, color: EeccColors.textSecondary),
            onPressed: onShare,
          ),
        ],
      ),
    );
  }

  Widget _emptyState(String message) => Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Text(message, textAlign: TextAlign.center, style: EeccType.caption()),
        ),
      );

  Widget _buildMiniPlayer() {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
      decoration: BoxDecoration(
        color: EeccColors.primaryDark,
      ),
      child: SafeArea(
        top: false,
        child: Row(
          children: [
            const Icon(Icons.graphic_eq_rounded, color: Colors.white, size: 26),
            const SizedBox(width: 12),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                mainAxisSize: MainAxisSize.min,
                children: [
                  Text(
                    _currentAudioTitle,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(color: Colors.white, fontWeight: FontWeight.bold, fontSize: 13),
                  ),
                  Text(
                    _currentAudioSpeaker,
                    style: const TextStyle(color: Colors.white70, fontSize: 11),
                  ),
                ],
              ),
            ),
            IconButton(
              icon: Icon(_isPlaying ? Icons.pause_rounded : Icons.play_arrow_rounded, color: Colors.white),
              onPressed: () => _isPlaying ? _audioPlayer.pause() : _audioPlayer.play(),
            ),
            IconButton(
              icon: const Icon(Icons.close_rounded, color: Colors.white70),
              onPressed: () async {
                await _audioPlayer.stop();
                setState(() => _currentlyPlayingId = null);
              },
            ),
          ],
        ),
      ),
    );
  }
}
