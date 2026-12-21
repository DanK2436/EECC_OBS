import 'package:flutter/foundation.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import '../models/event_model.dart';
import '../models/replay_model.dart';
import '../models/podcast_model.dart';
import '../models/bible_model.dart';
import '../constants/config.dart';

/// Service d'accès aux données cloud Supabase pour EECC TV.
/// `studio_live` (id = 1) est l'unique source de vérité de l'état EN DIRECT.
class EeccDataService {
  static final EeccDataService _instance = EeccDataService._internal();
  factory EeccDataService() => _instance;
  EeccDataService._internal();

  SupabaseClient get _client => Supabase.instance.client;

  static bool _isUnreachableLocalUrl(String? url) {
    if (url == null || url.trim().isEmpty) return true;
    final lower = url.toLowerCase();
    return lower.contains('127.0.0.1') || lower.contains('localhost');
  }

  /// Récupère le culte en direct (`studio_live` uniquement) ou le prochain culte programmé.
  /// [strict] : en cas d'erreur réseau sur `studio_live`, lève l'erreur au lieu de répondre
  /// « hors direct ». Le lecteur ne doit pas couper le direct pour un simple raté de connexion.
  Future<ChurchEvent> getCurrentOrNextEvent({bool strict = false}) async {
    String? studioTitle;
    String? studioSpeaker;
    String? studioTheme;

    try {
      Map<String, dynamic>? studio;
      try {
        studio = await _fetchStudioLive();
      } catch (_) {
        if (strict) rethrow;
        studio = null;
      }

      if (studio != null) {
        studioTitle = studio['title'] as String?;
        studioSpeaker = studio['speaker'] as String?;
        studioTheme = studio['theme'] as String?;
        final playback = studio['playback_url'] as String?;

        // Le téléphone ne passe EN DIRECT que si EECC Studio a activé `is_live == true` avec une URL cloud joignable
        if (studio['is_live'] == true && !_isUnreachableLocalUrl(playback)) {
          return ChurchEvent(
            id: 'studio-live',
            title: (studioTitle?.isNotEmpty == true) ? studioTitle! : 'Culte en direct',
            description: 'Direct officiel publié par EECC Studio.',
            startTime: DateTime.tryParse(studio['updated_at'] as String? ?? '') ?? DateTime.now(),
            status: 'live',
            liveStreamUrl: playback,
            speaker: (studioSpeaker?.isNotEmpty == true) ? studioSpeaker : 'Pasteur Principal',
            theme: (studioTheme?.isNotEmpty == true) ? studioTheme : 'Culte en direct',
          );
        }
      }

      // Hors direct : récupérer le prochain culte programmé SANS jamais forcer status = 'live'
      final upcomingData = await _client
          .from('events')
          .select('id, title, description, start_time, status, live_stream_url, sermons(speaker, theme)')
          .neq('status', 'live')
          .order('start_time', ascending: false)
          .limit(1)
          .maybeSingle();

      if (upcomingData != null) {
        final mapped = _mapJsonToChurchEvent(upcomingData);
        return ChurchEvent(
          id: mapped.id,
          title: (studioTitle?.isNotEmpty == true) ? studioTitle! : mapped.title,
          description: mapped.description,
          startTime: mapped.startTime,
          status: 'scheduled',
          liveStreamUrl: null,
          speaker: (studioSpeaker?.isNotEmpty == true) ? studioSpeaker : mapped.speaker,
          theme: (studioTheme?.isNotEmpty == true) ? studioTheme : mapped.theme,
        );
      }
    } catch (e) {
      if (strict) rethrow;
      debugPrint('Erreur lors de la récupération Supabase events: $e');
    }

    return ChurchEvent(
      id: 'default-scheduled-event',
      title: (studioTitle?.isNotEmpty == true) ? studioTitle! : 'Culte EECC',
      description: 'Bienvenue sur EECC TV. Le direct démarrera dès sa publication par la régie.',
      startTime: DateTime.now().add(const Duration(hours: 2)),
      status: 'scheduled',
      liveStreamUrl: null,
      speaker: (studioSpeaker?.isNotEmpty == true) ? studioSpeaker : 'Pasteur Principal',
      theme: (studioTheme?.isNotEmpty == true) ? studioTheme : 'La Gloire de la Résurrection',
    );
  }

  /// `get_studio_live()` calcule côté serveur si la régie diffuse encore
  /// (battement de cœur reçu dans les 45 dernières secondes). Ainsi un direct
  /// abandonné (régie fermée, plantée, sans Internet) n'est plus annoncé.
  /// Repli sur la table si la fonction n'existe pas encore sur la base.
  bool _heartbeatRpcMissing = false;

  Future<Map<String, dynamic>?> _fetchStudioLive() async {
    if (!_heartbeatRpcMissing) {
      try {
        final rows = await _client.rpc('get_studio_live');
        if (rows is List && rows.isNotEmpty) {
          return Map<String, dynamic>.from(rows.first as Map);
        }
        if (rows is Map) return Map<String, dynamic>.from(rows);
        return null;
      } on PostgrestException catch (e) {
        // PGRST202 / 42883 : fonction absente (migration pas encore appliquée).
        if (e.code == 'PGRST202' || e.code == '42883' || e.code == '404') {
          _heartbeatRpcMissing = true;
        } else {
          rethrow;
        }
      }
    }
    return await _client
        .from('studio_live')
        .select('id, is_live, title, speaker, theme, playback_url, updated_at')
        .eq('id', 1)
        .maybeSingle();
  }

  ChurchEvent _mapJsonToChurchEvent(Map<String, dynamic> json) {
    String? speaker;
    String? theme;

    final sermons = json['sermons'];
    if (sermons is List && sermons.isNotEmpty) {
      final firstSermon = sermons.first as Map<String, dynamic>;
      speaker = firstSermon['speaker'] as String?;
      theme = firstSermon['theme'] as String?;
    } else if (sermons is Map<String, dynamic>) {
      speaker = sermons['speaker'] as String?;
      theme = sermons['theme'] as String?;
    }

    return ChurchEvent(
      id: json['id']?.toString() ?? 'evt-supabase',
      title: json['title'] as String? ?? 'Culte dominical EECC',
      description: json['description'] as String? ??
          'Diffusion officielle de l\'Église Évangélique les Cohéritiers du Christ',
      startTime: json['start_time'] != null ? DateTime.parse(json['start_time'].toString()) : DateTime.now(),
      status: 'scheduled',
      liveStreamUrl: null,
      speaker: speaker ?? 'Pasteur Principal',
      theme: theme ?? 'Culte d\'Adoration et de Louange',
    );
  }

  Future<List<ReplayItem>> getReplaysCatalog() async {
    try {
      final data = await _client
          .from('platform_replays')
          .select('id, event_id, platform, external_id, url, availability_status, created_at, events(title, description, start_time, sermons(speaker))')
          .inFilter('availability_status', ['available', 'unverified'])
          .order('created_at', ascending: false);

      if (data is List) {
        return data.map((item) {
          final map = item as Map<String, dynamic>;
          final event = map['events'] as Map<String, dynamic>?;
          final title = event?['title'] as String? ?? 'Culte de louange et enseignement';

          String? speaker;
          final sermons = event?['sermons'];
          if (sermons is List && sermons.isNotEmpty) {
            speaker = (sermons.first as Map<String, dynamic>)['speaker'] as String?;
          } else if (sermons is Map<String, dynamic>) {
            speaker = sermons['speaker'] as String?;
          }

          // La régie range l'orateur dans la description de l'événement.
          final description = (event?['description'] as String?)?.trim() ?? '';
          if ((speaker == null || speaker.isEmpty) && description.isNotEmpty && description.length <= 120) {
            speaker = description;
          }

          final date = DateTime.tryParse(event?['start_time']?.toString() ?? '') ??
              DateTime.tryParse(map['created_at']?.toString() ?? '') ??
              DateTime.now();

          return ReplayItem(
            id: map['id']?.toString() ?? '',
            eventId: map['event_id']?.toString() ?? '',
            title: title,
            platform: map['platform']?.toString() ?? 'other',
            url: map['url']?.toString() ?? '',
            speaker: speaker,
            date: date,
            durationText: null,
          );
        }).toList();
      }
    } catch (e) {
      debugPrint('Erreur lors de la récupération des replays Supabase: $e');
    }
    return [];
  }

  /// Récupère les podcasts publiés depuis `sermons` (écrits par EECC Studio) et `media_assets`
  Future<List<PodcastItem>> getPodcasts() async {
    final storageBaseUrl = '${EeccConfig.supabaseUrl}/storage/v1/object/public';
    final List<PodcastItem> results = [];
    final Set<String> seenIds = {};

    try {
      // 1. Podcasts publiés par EECC Studio dans `sermons`
      final sermonRows = await _client
          .from('sermons')
          .select('id, title, speaker, theme, date, podcast_url, podcast_duration_seconds, created_at')
          .eq('is_published', true)
          .not('podcast_url', 'is', null)
          .order('date', ascending: false);

      if (sermonRows is List) {
        for (final raw in sermonRows) {
          final map = raw as Map<String, dynamic>;
          final audioUrl = (map['podcast_url'] as String? ?? '').trim();
          if (audioUrl.isEmpty) continue;
          final id = map['id']?.toString() ?? '';
          if (seenIds.add(id)) {
            results.add(PodcastItem(
              id: id,
              title: map['title'] as String? ?? 'Podcast EECC',
              speaker: map['speaker'] as String? ?? 'Pasteur Principal',
              theme: map['theme'] as String? ?? 'Parole de Vie',
              date: DateTime.tryParse(map['date']?.toString() ?? map['created_at']?.toString() ?? '') ?? DateTime.now(),
              audioUrl: audioUrl,
              durationSeconds: (map['podcast_duration_seconds'] as num?)?.toInt() ?? 1800,
              documentPdfUrl: null,
            ));
          }
        }
      }

      // 2. Complément éventuel dans `media_assets`
      final mediaRows = await _client
          .from('media_assets')
          .select('id, title, storage_bucket, storage_path, public_url, duration_seconds, created_at, sermons(title, speaker, theme, date)')
          .eq('type', 'podcast')
          .order('created_at', ascending: false);

      if (mediaRows is List) {
        for (final item in mediaRows) {
          final map = item as Map<String, dynamic>;
          final id = map['id']?.toString() ?? '';
          if (!seenIds.add(id)) continue;
          final sermon = map['sermons'] as Map<String, dynamic>?;
          final publicUrl = map['public_url'] as String?;
          final storagePath = map['storage_path'] as String?;
          final bucket = map['storage_bucket'] as String? ?? 'podcasts';
          final audioUrl = publicUrl ?? '$storageBaseUrl/$bucket/$storagePath';
          results.add(PodcastItem(
            id: id,
            title: map['title'] as String? ?? sermon?['title'] as String? ?? 'Prédication inspirée',
            speaker: sermon?['speaker'] as String? ?? 'Pasteur Principal',
            theme: sermon?['theme'] as String? ?? 'Parole de Vie',
            date: DateTime.tryParse(map['created_at']?.toString() ?? '') ?? DateTime.now(),
            audioUrl: audioUrl,
            durationSeconds: (map['duration_seconds'] as int?) ?? 1800,
            documentPdfUrl: null,
          ));
        }
      }
    } catch (e) {
      debugPrint('Erreur podcasts Supabase: $e');
    }

    return results;
  }

  final List<void Function(Map<String, dynamic> row)> _captionListeners = [];
  RealtimeChannel? _captionChannel;

  void Function() watchLiveCaption(void Function(Map<String, dynamic> row) onRow) {
    _captionListeners.add(onRow);
    _captionChannel ??= _client
        .channel('eecc-studio-live')
        .onPostgresChanges(
          event: PostgresChangeEvent.all,
          schema: 'public',
          table: 'studio_live',
          callback: (payload) {
            final row = payload.newRecord;
            for (final listener in List<void Function(Map<String, dynamic>)>.from(_captionListeners)) {
              listener(row);
            }
          },
        )
        .subscribe();
    return () => _captionListeners.remove(onRow);
  }

  Future<List<BibleBook>> getBibleBooks() async {
    return [
      BibleBook(id: 1, code: 'GEN', name: 'Genèse', testament: 'OT', chapterCount: 50),
      BibleBook(id: 19, code: 'PSA', name: 'Psaumes', testament: 'OT', chapterCount: 150),
      BibleBook(id: 20, code: 'PRO', name: 'Proverbes', testament: 'OT', chapterCount: 31),
      BibleBook(id: 40, code: 'MAT', name: 'Matthieu', testament: 'NT', chapterCount: 28),
      BibleBook(id: 43, code: 'JHN', name: 'Jean', testament: 'NT', chapterCount: 21),
      BibleBook(id: 45, code: 'ROM', name: 'Romains', testament: 'NT', chapterCount: 16),
      BibleBook(id: 66, code: 'REV', name: 'Apocalypse', testament: 'NT', chapterCount: 22),
    ];
  }
}
