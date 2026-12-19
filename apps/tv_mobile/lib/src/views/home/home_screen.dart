import 'package:flutter/material.dart';
import '../../constants/colors.dart';
import '../../constants/typography.dart';
import '../shared/live_ring.dart';
import '../../models/event_model.dart';
import '../../models/replay_model.dart';
import '../../models/podcast_model.dart';
import '../../services/supabase_cms_service.dart';
import '../../services/supabase_service.dart';
import '../media/published_image.dart';
import '../donation/donation_modal.dart';
import 'package:url_launcher/url_launcher.dart';

class HomeScreen extends StatefulWidget {
  final Function(int) onNavigateTab;

  const HomeScreen({super.key, required this.onNavigateTab});

  @override
  State<HomeScreen> createState() => _HomeScreenState();
}

class _HomeScreenState extends State<HomeScreen> {
  final EeccDataService _dataService = EeccDataService();
  final SupabaseCmsService _cms = SupabaseCmsService();
  ChurchEvent? _currentEvent;
  List<ReplayItem> _replays = [];
  List<PodcastItem> _podcasts = [];
  List<CmsEventBanner> _banners = [];
  bool _isLoading = true;
  void Function()? _stopCaption;
  dynamic _cmsChannel;

  @override
  void initState() {
    super.initState();
    _loadData();
    _stopCaption = _dataService.watchLiveCaption(_applyCaption);
    _cmsChannel = _cms.subscribeToCmsChanges(_loadData);
  }

  @override
  void dispose() {
    _stopCaption?.call();
    _cmsChannel?.unsubscribe();
    super.dispose();
  }

  void _applyCaption(Map<String, dynamic> row) {
    if (!mounted) return;
    final isLive = row['is_live'] == true;
    final playbackUrl = row['playback_url'] as String?;
    final title = (row['title'] as String?) ?? '';
    final speaker = row['speaker'] as String?;
    final theme = row['theme'] as String?;
    final current = _currentEvent;
    setState(() {
      _currentEvent = ChurchEvent(
        id: current?.id ?? 'studio-live',
        title: title.isNotEmpty ? title : (current?.title ?? 'Culte'),
        description: current?.description,
        startTime: current?.startTime ?? DateTime.now(),
        status: isLive && playbackUrl != null && playbackUrl.isNotEmpty ? 'live' : 'scheduled',
        liveStreamUrl: isLive ? playbackUrl : null,
        speaker: (speaker != null && speaker.isNotEmpty) ? speaker : current?.speaker,
        theme: (theme != null && theme.isNotEmpty) ? theme : current?.theme,
      );
    });
  }

  Future<void> _loadData() async {
    final event = await _dataService.getCurrentOrNextEvent();
    final replays = await _dataService.getReplaysCatalog();
    final podcasts = await _dataService.getPodcasts();
    final banners = await _cms.getActiveBanners();

    if (mounted) {
      setState(() {
        _currentEvent = event;
        _replays = replays;
        _podcasts = podcasts;
        _banners = banners.where((banner) => banner.imageUrl.trim().isNotEmpty).toList();
        _isLoading = false;
      });
    }
  }

  Future<void> _launchExternalUrl(String url) async {
    final uri = Uri.parse(url);
    if (await canLaunchUrl(uri)) {
      await launchUrl(uri, mode: LaunchMode.externalApplication);
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_isLoading) {
      return const Center(child: CircularProgressIndicator(color: EeccColors.primary));
    }

    return Scaffold(
      backgroundColor: EeccColors.background,
      appBar: AppBar(
        title: Row(
          children: [
            Image.asset('assets/images/logo_official.png', width: 34, height: 34, fit: BoxFit.contain),
            const SizedBox(width: 10),
            Text('EECC TV', style: EeccType.ui(size: 20, weight: FontWeight.w700)),
          ],
        ),
        actions: [
          TextButton.icon(
            onPressed: () => DonationModal.show(context),
            style: TextButton.styleFrom(foregroundColor: EeccColors.goldLiturgical),
            icon: const Icon(Icons.volunteer_activism_rounded, size: 20),
            label: const Text('Donner'),
          ),
          const SizedBox(width: 4),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: _loadData,
        color: EeccColors.primary,
        child: ListView(
          physics: const AlwaysScrollableScrollPhysics(),
          padding: const EdgeInsets.fromLTRB(16, 16, 16, 32),
          children: [
            _buildServiceHero(),
            if (_banners.isNotEmpty) ...[
              const SizedBox(height: 28),
              _sectionHeader('Affiches'),
              const SizedBox(height: 12),
              _buildBannersRail(),
            ],
            const SizedBox(height: 28),
            _buildGivingRow(),
            const SizedBox(height: 28),
            _sectionHeader('Replays', action: 'Tout voir', onAction: () => widget.onNavigateTab(1)),
            const SizedBox(height: 4),
            _buildReplaysList(),
            const SizedBox(height: 28),
            _sectionHeader('Prédications à écouter', action: 'Médiathèque', onAction: () => widget.onNavigateTab(2)),
            const SizedBox(height: 4),
            _buildPodcastsList(),
          ],
        ),
      ),
    );
  }

  Widget _sectionHeader(String title, {String? action, VoidCallback? onAction}) {
    return Row(
      children: [
        Expanded(child: Text(title, style: EeccType.section())),
        if (action != null) TextButton(onPressed: onAction, child: Text(action)),
      ],
    );
  }

  /// L'ouverture de l'appli : le culte. Cerclé de l'anneau rouge quand il est en direct.
  Widget _buildServiceHero() {
    final event = _currentEvent;
    final isLive = event?.isLive ?? false;
    final details = [
      if ((event?.speaker ?? '').isNotEmpty) event!.speaker!,
      if ((event?.theme ?? '').isNotEmpty) event!.theme!,
    ];

    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        GestureDetector(
          onTap: () => widget.onNavigateTab(1),
          child: LiveRingFrame(
            isLive: isLive,
            child: AspectRatio(
              aspectRatio: 16 / 9,
              child: ColoredBox(
                color: EeccColors.primaryDark,
                child: Stack(
                  alignment: Alignment.center,
                  children: [
                    Opacity(
                      opacity: isLive ? 0.35 : 0.9,
                      child: Image.asset('assets/images/logo_official.png', width: 92, height: 92),
                    ),
                    if (isLive)
                      Container(
                        width: 64,
                        height: 64,
                        decoration: const BoxDecoration(color: Colors.white, shape: BoxShape.circle),
                        child: const Icon(Icons.play_arrow_rounded, size: 40, color: EeccColors.liveRed),
                      ),
                  ],
                ),
              ),
            ),
          ),
        ),
        const SizedBox(height: 14),
        LiveStatusLabel(
          isLive: isLive,
          offLabel: event == null ? 'Prochain culte' : 'Prochain culte, ${_formatServiceDate(event.startTime)}',
        ),
        const SizedBox(height: 6),
        Text(event?.title ?? 'Culte EECC', style: EeccType.ui(size: 22, weight: FontWeight.w700, height: 1.25)),
        if (details.isNotEmpty) ...[
          const SizedBox(height: 4),
          Text(details.join(', '), style: EeccType.ui(size: 15, color: EeccColors.textSecondary, height: 1.4)),
        ],
        const SizedBox(height: 14),
        if (isLive)
          FilledButton.icon(
            style: FilledButton.styleFrom(backgroundColor: EeccColors.liveRed),
            onPressed: () => widget.onNavigateTab(1),
            icon: const Icon(Icons.play_arrow_rounded),
            label: const Text('Regarder le direct'),
          )
        else
          OutlinedButton.icon(
            onPressed: () => widget.onNavigateTab(1),
            icon: const Icon(Icons.video_library_outlined),
            label: const Text('Revoir les cultes'),
          ),
      ],
    );
  }

  static const _days = ['lundi', 'mardi', 'mercredi', 'jeudi', 'vendredi', 'samedi', 'dimanche'];
  static const _months = [
    'janvier', 'février', 'mars', 'avril', 'mai', 'juin',
    'juillet', 'août', 'septembre', 'octobre', 'novembre', 'décembre',
  ];

  String _formatServiceDate(DateTime date) {
    final local = date.toLocal();
    final hour = local.hour.toString().padLeft(2, '0');
    final minute = local.minute.toString().padLeft(2, '0');
    return '${_days[local.weekday - 1]} ${local.day} ${_months[local.month - 1]} à $hour:$minute';
  }

  Widget _buildBannersRail() {
    return SizedBox(
      height: 210,
      child: ListView.separated(
        scrollDirection: Axis.horizontal,
        itemCount: _banners.length,
        separatorBuilder: (_, __) => const SizedBox(width: 12),
        itemBuilder: (context, index) {
          final banner = _banners[index];
          return GestureDetector(
            onTap: () => openImageViewer(context, banner.imageUrl, banner.title),
            child: SizedBox(
              width: 280,
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Expanded(
                    child: ClipRRect(
                      borderRadius: BorderRadius.circular(12),
                      child: PublishedImage(url: banner.imageUrl),
                    ),
                  ),
                  const SizedBox(height: 8),
                  Text(
                    banner.title,
                    maxLines: 1,
                    overflow: TextOverflow.ellipsis,
                    style: EeccType.ui(size: 15, weight: FontWeight.w700),
                  ),
                  if ((banner.subtitle ?? '').isNotEmpty)
                    Text(
                      banner.subtitle!,
                      maxLines: 1,
                      overflow: TextOverflow.ellipsis,
                      style: EeccType.caption(),
                    ),
                ],
              ),
            ),
          );
        },
      ),
    );
  }

  /// Le don : une ligne calme, en or (couleur réservée à l'Écriture et aux dons).
  Widget _buildGivingRow() {
    return InkWell(
      onTap: () => DonationModal.show(context),
      child: Container(
        padding: const EdgeInsets.symmetric(vertical: 14),
        decoration: const BoxDecoration(
          border: Border.symmetric(horizontal: BorderSide(color: EeccColors.border)),
        ),
        child: Row(
          children: [
            const Icon(Icons.volunteer_activism_rounded, color: EeccColors.goldLiturgical, size: 28),
            const SizedBox(width: 14),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text('Soutenir l\'œuvre', style: EeccType.ui(size: 15, weight: FontWeight.w700)),
                  const SizedBox(height: 2),
                  Text('Dîme et offrande par Mobile Money ou carte', style: EeccType.caption()),
                ],
              ),
            ),
            Text('Donner', style: EeccType.ui(size: 15, weight: FontWeight.w700, color: EeccColors.goldLiturgical)),
          ],
        ),
      ),
    );
  }

  Widget _emptyLine(String text) => Padding(
        padding: const EdgeInsets.symmetric(vertical: 12),
        child: Text(text, style: EeccType.caption()),
      );

  Widget _buildReplaysList() {
    if (_replays.isEmpty) {
      return _emptyLine('Les cultes passés apparaîtront ici après leur diffusion.');
    }
    final shown = _replays.take(5).toList();
    return Column(
      children: [
        for (var i = 0; i < shown.length; i++) ...[
          if (i > 0) const Divider(),
          _replayRow(shown[i]),
        ],
      ],
    );
  }

  Widget _replayRow(ReplayItem replay) {
    final (color, label) = _platform(replay.platform);
    final meta = [
      label,
      if ((replay.speaker ?? '').isNotEmpty) replay.speaker!,
      if ((replay.durationText ?? '').isNotEmpty) replay.durationText!,
    ].join(', ');
    return ListTile(
      contentPadding: EdgeInsets.zero,
      onTap: () => _launchExternalUrl(replay.url),
      leading: Container(
        width: 44,
        height: 44,
        decoration: BoxDecoration(color: color, borderRadius: BorderRadius.circular(10)),
        child: const Icon(Icons.play_arrow_rounded, color: Colors.white),
      ),
      title: Text(replay.title, maxLines: 2, overflow: TextOverflow.ellipsis),
      subtitle: Text(meta, maxLines: 1, overflow: TextOverflow.ellipsis),
      trailing: const Icon(Icons.open_in_new_rounded, size: 18, color: EeccColors.textMuted),
    );
  }

  Widget _buildPodcastsList() {
    if (_podcasts.isEmpty) {
      return _emptyLine('Aucune prédication publiée pour le moment.');
    }
    final shown = _podcasts.take(5).toList();
    return Column(
      children: [
        for (var i = 0; i < shown.length; i++) ...[
          if (i > 0) const Divider(),
          ListTile(
            contentPadding: EdgeInsets.zero,
            onTap: () => widget.onNavigateTab(2),
            leading: Container(
              width: 44,
              height: 44,
              decoration: BoxDecoration(color: EeccColors.primary, borderRadius: BorderRadius.circular(10)),
              child: const Icon(Icons.headphones_rounded, color: Colors.white),
            ),
            title: Text(shown[i].title, maxLines: 2, overflow: TextOverflow.ellipsis),
            subtitle: Text('${shown[i].speaker}, ${shown[i].formattedDuration}'),
            trailing: const Icon(Icons.play_circle_outline_rounded, color: EeccColors.primary, size: 30),
          ),
        ],
      ],
    );
  }

  (Color, String) _platform(String platform) {
    switch (platform.toLowerCase()) {
      case 'facebook':
        return (const Color(0xFF1877F2), 'Facebook');
      case 'tiktok':
        return (Colors.black, 'TikTok');
      case 'youtube':
        return (const Color(0xFFFF0000), 'YouTube');
      default:
        return (EeccColors.primary, platform.isEmpty ? 'Replay' : platform);
    }
  }
}
