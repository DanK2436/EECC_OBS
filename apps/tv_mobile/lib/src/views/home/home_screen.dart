import 'package:flutter/material.dart';
import '../../constants/colors.dart';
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
        backgroundColor: EeccColors.surface,
        elevation: 0,
        title: Row(
          children: [
            ClipRRect(
              borderRadius: BorderRadius.circular(8),
              child: Image.asset(
                'assets/images/logo_official.png',
                width: 34,
                height: 34,
                fit: BoxFit.contain,
              ),
            ),
            const SizedBox(width: 10),
            const Text(
              'EECC TV',
              style: TextStyle(
                fontWeight: FontWeight.bold,
                fontSize: 20,
                color: EeccColors.textMain,
              ),
            ),
          ],
        ),
        actions: [
          IconButton(
            icon: const Icon(Icons.notifications_none_rounded, color: EeccColors.slate),
            onPressed: () {},
          ),
          IconButton(
            icon: const Icon(Icons.favorite_outline_rounded, color: EeccColors.primary),
            onPressed: () => DonationModal.show(context),
          ),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: _loadData,
        color: EeccColors.primary,
        child: SingleChildScrollView(
          physics: const AlwaysScrollableScrollPhysics(),
          padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 12),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              // 1. BANNIÈRE DIRECT OU PROCHAIN CULTE
              _buildLiveOrScheduledCard(),

              if (_banners.isNotEmpty) ...[
                const SizedBox(height: 20),
                const Text(
                  'Affiches',
                  style: TextStyle(fontSize: 18, fontWeight: FontWeight.bold, color: EeccColors.textMain),
                ),
                const SizedBox(height: 10),
                SizedBox(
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
                              const SizedBox(height: 6),
                              Text(
                                banner.title,
                                maxLines: 1,
                                overflow: TextOverflow.ellipsis,
                                style: const TextStyle(fontWeight: FontWeight.w600, color: EeccColors.textMain),
                              ),
                              if ((banner.subtitle ?? '').isNotEmpty)
                                Text(
                                  banner.subtitle!,
                                  maxLines: 1,
                                  overflow: TextOverflow.ellipsis,
                                  style: const TextStyle(fontSize: 12, color: EeccColors.textSecondary),
                                ),
                            ],
                          ),
                        ),
                      );
                    },
                  ),
                ),
              ],

              const SizedBox(height: 16),

              // 2. BANNIÈRE SOUTENIR L'ÉGLISE
              _buildDonationCard(),

              const SizedBox(height: 24),

              // 3. RAIL HORIZONTAL : REPLAYS À RETROUVER (YouTube, Facebook, TikTok)
              _buildReplaysRail(),

              const SizedBox(height: 24),

              // 4. RAIL HORIZONTAL : DERNIERS PODCASTS ET PRÉDICATIONS
              _buildPodcastsRail(),

              const SizedBox(height: 30),
            ],
          ),
        ),
      ),
    );
  }

  Widget _buildLiveOrScheduledCard() {
    final isLive = _currentEvent?.isLive ?? false;

    return Container(
      width: double.infinity,
      padding: const EdgeInsets.all(18),
      decoration: BoxDecoration(
        gradient: LinearGradient(
          colors: isLive
              ? [const Color(0xFF991B1B), const Color(0xFFDC2626)]
              : [EeccColors.primaryDark, EeccColors.primary],
          begin: Alignment.topLeft,
          end: Alignment.bottomRight,
        ),
        borderRadius: BorderRadius.circular(16),
        boxShadow: [
          BoxShadow(
            color: (isLive ? EeccColors.liveRed : EeccColors.primary).withOpacity(0.25),
            blurRadius: 10,
            offset: const Offset(0, 4),
          ),
        ],
      ),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Row(
            children: [
              Container(
                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
                decoration: BoxDecoration(
                  color: isLive ? Colors.white : Colors.white.withOpacity(0.2),
                  borderRadius: BorderRadius.circular(6),
                ),
                child: Row(
                  children: [
                    CircleAvatar(
                      radius: 4,
                      backgroundColor: isLive ? EeccColors.liveRed : Colors.white,
                    ),
                    const SizedBox(width: 6),
                    Text(
                      isLive ? 'EN DIRECT' : 'PROCHAIN CULTE',
                      style: TextStyle(
                        color: isLive ? EeccColors.liveRed : Colors.white,
                        fontSize: 11,
                        fontWeight: FontWeight.bold,
                        letterSpacing: 0.5,
                      ),
                    ),
                  ],
                ),
              ),
              const Spacer(),
              if (!isLive)
                const Text(
                  'Dimanche 09:00',
                  style: TextStyle(color: Colors.white70, fontSize: 13),
                ),
            ],
          ),
          const SizedBox(height: 12),
          Text(
            _currentEvent?.title ?? 'Culte EECC',
            style: const TextStyle(
              color: Colors.white,
              fontSize: 18,
              fontWeight: FontWeight.bold,
            ),
          ),
          const SizedBox(height: 6),
          Text(
            _currentEvent?.theme ?? 'La grâce infinie et la marche chrétienne',
            style: const TextStyle(color: Colors.white70, fontSize: 13),
          ),
          const SizedBox(height: 16),
          ElevatedButton.icon(
            style: ElevatedButton.styleFrom(
              backgroundColor: Colors.white,
              foregroundColor: isLive ? EeccColors.liveRed : EeccColors.primary,
              shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(10)),
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
            ),
            onPressed: () => widget.onNavigateTab(1), // Aller sur l'onglet Direct
            icon: Icon(isLive ? Icons.play_arrow_rounded : Icons.calendar_today_rounded, size: 20),
            label: Text(
              isLive ? 'Regarder le direct maintenant' : 'Accéder au direct & replays',
              style: const TextStyle(fontWeight: FontWeight.bold),
            ),
          ),
        ],
      ),
    );
  }

  Widget _buildDonationCard() {
    return Container(
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(
        color: EeccColors.surface,
        borderRadius: BorderRadius.circular(14),
        border: Border.all(color: EeccColors.border),
      ),
      child: Row(
        children: [
          Container(
            padding: const EdgeInsets.all(10),
            decoration: BoxDecoration(
              color: EeccColors.primary.withOpacity(0.08),
              borderRadius: BorderRadius.circular(10),
            ),
            child: const Icon(Icons.volunteer_activism_rounded, color: EeccColors.primary),
          ),
          const SizedBox(width: 12),
          const Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  'Soutenez la mission',
                  style: TextStyle(fontWeight: FontWeight.bold, fontSize: 14, color: EeccColors.textMain),
                ),
                Text(
                  'Dîmes et offrandes via Maishapay',
                  style: TextStyle(fontSize: 12, color: EeccColors.textSecondary),
                ),
              ],
            ),
          ),
          TextButton(
            onPressed: () => DonationModal.show(context),
            style: TextButton.styleFrom(
              foregroundColor: EeccColors.primary,
              textStyle: const TextStyle(fontWeight: FontWeight.bold),
            ),
            child: const Text('Donner'),
          ),
        ],
      ),
    );
  }

  Widget _buildReplaysRail() {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Row(
          mainAxisAlignment: MainAxisAlignment.spaceBetween,
          children: [
            const Text(
              'Replays à retrouver',
              style: TextStyle(
                fontSize: 17,
                fontWeight: FontWeight.bold,
                color: EeccColors.textMain,
              ),
            ),
            TextButton(
              onPressed: () => widget.onNavigateTab(1),
              child: const Text('Tout voir', style: TextStyle(color: EeccColors.primary)),
            ),
          ],
        ),
        const SizedBox(height: 10),
        SizedBox(
          height: 190,
          child: ListView.builder(
            scrollDirection: Axis.horizontal,
            itemCount: _replays.length,
            itemBuilder: (context, index) {
              final replay = _replays[index];
              return Container(
                width: 240,
                margin: const EdgeInsets.only(right: 12),
                decoration: BoxDecoration(
                  color: EeccColors.surface,
                  borderRadius: BorderRadius.circular(12),
                  border: Border.all(color: EeccColors.border),
                ),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Container(
                      height: 100,
                      decoration: BoxDecoration(
                        color: EeccColors.slate.withOpacity(0.1),
                        borderRadius: const BorderRadius.vertical(top: Radius.circular(12)),
                      ),
                      child: Stack(
                        alignment: Alignment.center,
                        children: [
                          const Icon(Icons.video_library_rounded, size: 40, color: EeccColors.slateLight),
                          Positioned(
                            bottom: 8,
                            right: 8,
                            child: Container(
                              padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
                              decoration: BoxDecoration(
                                color: Colors.black.withOpacity(0.7),
                                borderRadius: BorderRadius.circular(4),
                              ),
                              child: Text(
                                replay.durationText ?? 'Replay',
                                style: const TextStyle(color: Colors.white, fontSize: 10),
                              ),
                            ),
                          ),
                          Positioned(
                            top: 8,
                            left: 8,
                            child: _buildPlatformBadge(replay.platform),
                          ),
                        ],
                      ),
                    ),
                    Padding(
                      padding: const EdgeInsets.all(10),
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            replay.title,
                            maxLines: 2,
                            overflow: TextOverflow.ellipsis,
                            style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 12),
                          ),
                          const SizedBox(height: 6),
                          InkWell(
                            onTap: () => _launchExternalUrl(replay.url),
                            child: Row(
                              children: [
                                const Text(
                                  'Ouvrir sur la plateforme',
                                  style: TextStyle(
                                    fontSize: 11,
                                    fontWeight: FontWeight.w600,
                                    color: EeccColors.primary,
                                  ),
                                ),
                                const SizedBox(width: 4),
                                const Icon(Icons.open_in_new_rounded, size: 12, color: EeccColors.primary),
                              ],
                            ),
                          ),
                        ],
                      ),
                    ),
                  ],
                ),
              );
            },
          ),
        ),
      ],
    );
  }

  Widget _buildPodcastsRail() {
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Row(
          mainAxisAlignment: MainAxisAlignment.spaceBetween,
          children: [
            const Text(
              'Podcasts & Prédications',
              style: TextStyle(
                fontSize: 17,
                fontWeight: FontWeight.bold,
                color: EeccColors.textMain,
              ),
            ),
            TextButton(
              onPressed: () => widget.onNavigateTab(2),
              child: const Text('Médiathèque', style: TextStyle(color: EeccColors.primary)),
            ),
          ],
        ),
        const SizedBox(height: 8),
        ..._podcasts.map((podcast) {
          return Container(
            margin: const EdgeInsets.only(bottom: 10),
            padding: const EdgeInsets.all(12),
            decoration: BoxDecoration(
              color: EeccColors.surface,
              borderRadius: BorderRadius.circular(12),
              border: Border.all(color: EeccColors.border),
            ),
            child: Row(
              children: [
                Container(
                  padding: const EdgeInsets.all(12),
                  decoration: BoxDecoration(
                    color: EeccColors.primary.withOpacity(0.08),
                    borderRadius: BorderRadius.circular(10),
                  ),
                  child: const Icon(Icons.podcasts_rounded, color: EeccColors.primary),
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        podcast.title,
                        style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 13),
                        maxLines: 1,
                        overflow: TextOverflow.ellipsis,
                      ),
                      Text(
                        '${podcast.speaker} • ${podcast.formattedDuration}',
                        style: const TextStyle(fontSize: 11, color: EeccColors.textSecondary),
                      ),
                    ],
                  ),
                ),
                IconButton(
                  icon: const Icon(Icons.play_circle_fill_rounded, color: EeccColors.primary, size: 32),
                  onPressed: () => widget.onNavigateTab(2),
                ),
              ],
            ),
          );
        }).toList(),
      ],
    );
  }

  Widget _buildPlatformBadge(String platform) {
    Color color = Colors.red;
    String label = 'YouTube';

    if (platform == 'facebook') {
      color = const Color(0xFF1877F2);
      label = 'Facebook';
    } else if (platform == 'tiktok') {
      color = Colors.black;
      label = 'TikTok';
    }

    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
      decoration: BoxDecoration(
        color: color,
        borderRadius: BorderRadius.circular(4),
      ),
      child: Text(
        label,
        style: const TextStyle(color: Colors.white, fontSize: 9, fontWeight: FontWeight.bold),
      ),
    );
  }
}
