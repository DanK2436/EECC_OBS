import 'dart:convert';
import 'package:flutter/foundation.dart';
import 'package:share_plus/share_plus.dart';
import 'package:shared_preferences/shared_preferences.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import '../constants/config.dart';

class ContentCommentItem {
  final String id;
  final String contentType;
  final String contentId;
  final String authorName;
  final String commentText;
  final DateTime createdAt;

  ContentCommentItem({
    required this.id,
    required this.contentType,
    required this.contentId,
    required this.authorName,
    required this.commentText,
    required this.createdAt,
  });

  factory ContentCommentItem.fromJson(Map<String, dynamic> j) => ContentCommentItem(
        id: j['id']?.toString() ?? '',
        contentType: j['content_type']?.toString() ?? '',
        contentId: j['content_id']?.toString() ?? '',
        authorName: j['author_name']?.toString() ?? 'Fidèle EECC',
        commentText: j['comment_text']?.toString() ?? '',
        createdAt: DateTime.tryParse(j['created_at']?.toString() ?? '') ?? DateTime.now(),
      );
}

class ContentEngagementService {
  static final ContentEngagementService _instance = ContentEngagementService._internal();
  factory ContentEngagementService() => _instance;
  ContentEngagementService._internal();

  SupabaseClient get _client => Supabase.instance.client;
  String? _cachedShareBaseUrl;
  final Set<String> _viewedThisSession = {};

  Future<void> recordView(String contentType, String contentId, String title) async {
    final key = '$contentType:$contentId';
    if (_viewedThisSession.contains(key)) return;
    _viewedThisSession.add(key);

    try {
      final prefs = await SharedPreferences.getInstance();
      var viewerKey = prefs.getString('eecc_viewer_id');
      if (viewerKey == null || viewerKey.isEmpty) {
        viewerKey = 'dev-${DateTime.now().millisecondsSinceEpoch}';
        await prefs.setString('eecc_viewer_id', viewerKey);
      }

      await _client.rpc('record_content_view', params: {
        'p_content_type': contentType,
        'p_content_id': contentId,
        'p_content_title': title,
        'p_viewer_key': viewerKey,
      });
    } catch (e) {
      debugPrint('recordView: $e');
    }
  }

  Future<List<ContentCommentItem>> getComments(String contentType, String contentId) async {
    try {
      final res = await _client
          .from('content_comments')
          .select('id, content_type, content_id, author_name, comment_text, created_at')
          .eq('content_type', contentType)
          .eq('content_id', contentId)
          .eq('is_hidden', false)
          .order('created_at', ascending: false)
          .limit(80);
      if (res is List) {
        return res.map((j) => ContentCommentItem.fromJson(j as Map<String, dynamic>)).toList();
      }
    } catch (e) {
      debugPrint('getComments: $e');
    }
    return [];
  }

  Future<ContentCommentItem?> postComment({
    required String contentType,
    required String contentId,
    required String contentTitle,
    required String commentText,
  }) async {
    final user = _client.auth.currentUser;
    if (user == null) {
      throw Exception('Connectez-vous pour publier un commentaire.');
    }
    final clean = commentText.trim();
    if (clean.isEmpty) return null;

    String authorName = user.userMetadata?['display_name']?.toString() ?? '';
    if (authorName.isEmpty) {
      try {
        final prof = await _client
            .from('profiles')
            .select('display_name')
            .eq('id', user.id)
            .maybeSingle();
        authorName = (prof?['display_name'] as String?) ?? '';
      } catch (_) {}
    }
    if (authorName.isEmpty) {
      authorName = user.email?.split('@').first ?? 'Fidèle EECC';
    }

    final inserted = await _client
        .from('content_comments')
        .insert({
          'content_type': contentType,
          'content_id': contentId,
          'content_title': contentTitle,
          'user_id': user.id,
          'author_name': authorName,
          'comment_text': clean,
        })
        .select()
        .single();

    return ContentCommentItem.fromJson(inserted);
  }

  Future<String> getShareBaseUrl() async {
    if (_cachedShareBaseUrl != null && _cachedShareBaseUrl!.isNotEmpty) {
      return _cachedShareBaseUrl!;
    }
    try {
      final row = await _client
          .from('app_ecosystem_config')
          .select('share_web_base_url')
          .eq('id', 1)
          .maybeSingle();
      final url = row?['share_web_base_url'] as String?;
      if (url != null && url.trim().isNotEmpty) {
        _cachedShareBaseUrl = url.trim().endsWith('/') ? url.trim() : '${url.trim()}/';
        return _cachedShareBaseUrl!;
      }
    } catch (_) {}
    return 'https://eecc.tv/share/';
  }

  Future<void> shareContent({
    required String contentType,
    required String contentId,
    required String title,
    String? subtitle,
  }) async {
    final base = await getShareBaseUrl();
    final link = '${base}index.html?type=${Uri.encodeComponent(contentType)}&id=${Uri.encodeComponent(contentId)}';
    final text = subtitle != null && subtitle.isNotEmpty
        ? '$title\n$subtitle\n\nRegarder / Écouter sur EECC TV :\n$link'
        : '$title\n\nDécouvrir sur EECC TV :\n$link';
    await Share.share(text, subject: title);
  }

  Future<Map<String, String>> getStoreUrls() async {
    try {
      final row = await _client
          .from('app_ecosystem_config')
          .select('android_store_url, ios_store_url')
          .eq('id', 1)
          .maybeSingle();
      if (row != null) {
        return {
          'android': row['android_store_url']?.toString() ?? '',
          'ios': row['ios_store_url']?.toString() ?? '',
        };
      }
    } catch (_) {}
    return {
      'android': EeccConfig.churchWebsite,
      'ios': EeccConfig.churchWebsite,
    };
  }
}
