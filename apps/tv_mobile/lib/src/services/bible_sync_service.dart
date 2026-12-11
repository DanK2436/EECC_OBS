import 'dart:convert';
import 'package:flutter/material.dart';
import 'package:shared_preferences/shared_preferences.dart';
import 'package:supabase_flutter/supabase_flutter.dart';
import 'bible_local_service.dart';

class BibleBookmark {
  final String book;
  final int chapter;
  final int verse;
  final String? note;
  final DateTime createdAt;

  BibleBookmark({
    required this.book,
    required this.chapter,
    required this.verse,
    this.note,
    required this.createdAt,
  });

  String get coordKey => '$book:$chapter:$verse';

  Map<String, dynamic> toJson() => {
        'book': book,
        'chapter': chapter,
        'verse': verse,
        'note': note,
        'created_at': createdAt.toIso8601String(),
      };

  factory BibleBookmark.fromJson(Map<String, dynamic> j) => BibleBookmark(
        book: BibleLocalService.normalizeBookKey(j['book'] as String? ?? 'Genesis'),
        chapter: (j['chapter'] as num?)?.toInt() ?? 1,
        verse: (j['verse'] as num?)?.toInt() ?? 1,
        note: j['note'] as String?,
        createdAt: DateTime.tryParse(j['created_at']?.toString() ?? '') ?? DateTime.now(),
      );
}

class BibleHighlight {
  final String book;
  final int chapter;
  final int verse;
  final String colorHex;
  final DateTime updatedAt;

  BibleHighlight({
    required this.book,
    required this.chapter,
    required this.verse,
    required this.colorHex,
    required this.updatedAt,
  });

  String get coordKey => '$book:$chapter:$verse';

  Color get color {
    final hex = colorHex.replaceFirst('#', '');
    final value = int.tryParse(hex.length == 6 ? 'FF$hex' : hex, radix: 16);
    return value != null ? Color(value) : const Color(0xFFFEF08A);
  }

  Map<String, dynamic> toJson() => {
        'book': book,
        'chapter': chapter,
        'verse': verse,
        'color_hex': colorHex,
        'updated_at': updatedAt.toIso8601String(),
      };

  factory BibleHighlight.fromJson(Map<String, dynamic> j) => BibleHighlight(
        book: BibleLocalService.normalizeBookKey(j['book'] as String? ?? 'Genesis'),
        chapter: (j['chapter'] as num?)?.toInt() ?? 1,
        verse: (j['verse'] as num?)?.toInt() ?? 1,
        colorHex: j['color_hex'] as String? ?? '#FEF08A',
        updatedAt: DateTime.tryParse(j['updated_at']?.toString() ?? '') ?? DateTime.now(),
      );
}

/// Service hors-ligne + synchronisation Supabase des Favoris et Surlignages bibliques.
class BibleSyncService extends ChangeNotifier {
  static final BibleSyncService _instance = BibleSyncService._internal();
  factory BibleSyncService() => _instance;
  BibleSyncService._internal();

  static const _prefsBookmarksKey = 'eecc_bible_bookmarks_v1';
  static const _prefsHighlightsKey = 'eecc_bible_highlights_v1';

  final Map<String, BibleBookmark> _bookmarks = {};
  final Map<String, BibleHighlight> _highlights = {};
  bool _loaded = false;

  List<BibleBookmark> get bookmarks =>
      _bookmarks.values.toList()..sort((a, b) => b.createdAt.compareTo(a.createdAt));

  List<BibleHighlight> get highlights =>
      _highlights.values.toList()..sort((a, b) => b.updatedAt.compareTo(a.updatedAt));

  SupabaseClient? get _client {
    try {
      return Supabase.instance.client;
    } catch (_) {
      return null;
    }
  }

  Future<void> init() async {
    if (_loaded) return;
    _loaded = true;
    final prefs = await SharedPreferences.getInstance();

    final rawBm = prefs.getString(_prefsBookmarksKey);
    if (rawBm != null && rawBm.isNotEmpty) {
      try {
        final list = jsonDecode(rawBm) as List<dynamic>;
        for (final item in list) {
          final b = BibleBookmark.fromJson(item as Map<String, dynamic>);
          _bookmarks[b.coordKey] = b;
        }
      } catch (_) {}
    }

    final rawHl = prefs.getString(_prefsHighlightsKey);
    if (rawHl != null && rawHl.isNotEmpty) {
      try {
        final list = jsonDecode(rawHl) as List<dynamic>;
        for (final item in list) {
          final h = BibleHighlight.fromJson(item as Map<String, dynamic>);
          _highlights[h.coordKey] = h;
        }
      } catch (_) {}
    }

    await pullFromCloud();
    notifyListeners();
  }

  bool isBookmarked(String book, int chapter, int verse) =>
      _bookmarks.containsKey('${BibleLocalService.normalizeBookKey(book)}:$chapter:$verse');

  BibleHighlight? highlightFor(String book, int chapter, int verse) =>
      _highlights['${BibleLocalService.normalizeBookKey(book)}:$chapter:$verse'];

  Future<void> toggleBookmark(String book, int chapter, int verse, {String? note}) async {
    final norm = BibleLocalService.normalizeBookKey(book);
    final key = '$norm:$chapter:$verse';
    final exists = _bookmarks.containsKey(key);

    if (exists) {
      _bookmarks.remove(key);
      await _persistLocal();
      notifyListeners();
      await _deleteRemoteBookmark(norm, chapter, verse);
    } else {
      final bm = BibleBookmark(
        book: norm,
        chapter: chapter,
        verse: verse,
        note: note,
        createdAt: DateTime.now(),
      );
      _bookmarks[key] = bm;
      await _persistLocal();
      notifyListeners();
      await _upsertRemoteBookmark(bm);
    }
  }

  Future<void> setHighlight(String book, int chapter, int verse, String? colorHex) async {
    final norm = BibleLocalService.normalizeBookKey(book);
    final key = '$norm:$chapter:$verse';

    if (colorHex == null || colorHex.isEmpty) {
      _highlights.remove(key);
      await _persistLocal();
      notifyListeners();
      await _deleteRemoteHighlight(norm, chapter, verse);
      return;
    }

    final hl = BibleHighlight(
      book: norm,
      chapter: chapter,
      verse: verse,
      colorHex: colorHex,
      updatedAt: DateTime.now(),
    );
    _highlights[key] = hl;
    await _persistLocal();
    notifyListeners();
    await _upsertRemoteHighlight(hl);
  }

  Future<void> _persistLocal() async {
    try {
      final prefs = await SharedPreferences.getInstance();
      await prefs.setString(
        _prefsBookmarksKey,
        jsonEncode(_bookmarks.values.map((e) => e.toJson()).toList()),
      );
      await prefs.setString(
        _prefsHighlightsKey,
        jsonEncode(_highlights.values.map((e) => e.toJson()).toList()),
      );
    } catch (_) {}
  }

  Future<void> pullFromCloud() async {
    final client = _client;
    final user = client?.auth.currentUser;
    if (client == null || user == null) return;

    try {
      final bmRows = await client.from('user_bible_bookmarks').select().eq('user_id', user.id);
      if (bmRows is List) {
        for (final r in bmRows) {
          final b = BibleBookmark.fromJson(r as Map<String, dynamic>);
          _bookmarks[b.coordKey] = b;
        }
      }
      final hlRows = await client.from('user_bible_highlights').select().eq('user_id', user.id);
      if (hlRows is List) {
        for (final r in hlRows) {
          final h = BibleHighlight.fromJson(r as Map<String, dynamic>);
          _highlights[h.coordKey] = h;
        }
      }
      await _persistLocal();
    } catch (_) {}
  }

  Future<void> _upsertRemoteBookmark(BibleBookmark bm) async {
    final user = _client?.auth.currentUser;
    if (_client == null || user == null) return;
    try {
      await _client!.from('user_bible_bookmarks').upsert({
        'user_id': user.id,
        ...bm.toJson(),
      }, onConflict: 'user_id,book,chapter,verse');
    } catch (_) {}
  }

  Future<void> _deleteRemoteBookmark(String book, int chapter, int verse) async {
    final user = _client?.auth.currentUser;
    if (_client == null || user == null) return;
    try {
      await _client!
          .from('user_bible_bookmarks')
          .delete()
          .eq('user_id', user.id)
          .eq('book', book)
          .eq('chapter', chapter)
          .eq('verse', verse);
    } catch (_) {}
  }

  Future<void> _upsertRemoteHighlight(BibleHighlight hl) async {
    final user = _client?.auth.currentUser;
    if (_client == null || user == null) return;
    try {
      await _client!.from('user_bible_highlights').upsert({
        'user_id': user.id,
        ...hl.toJson(),
      }, onConflict: 'user_id,book,chapter,verse');
    } catch (_) {}
  }

  Future<void> _deleteRemoteHighlight(String book, int chapter, int verse) async {
    final user = _client?.auth.currentUser;
    if (_client == null || user == null) return;
    try {
      await _client!
          .from('user_bible_highlights')
          .delete()
          .eq('user_id', user.id)
          .eq('book', book)
          .eq('chapter', chapter)
          .eq('verse', verse);
    } catch (_) {}
  }
}
