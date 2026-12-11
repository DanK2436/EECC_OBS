import 'dart:convert';
import 'package:flutter/services.dart';
import 'package:shared_preferences/shared_preferences.dart';

class LocalBibleBook {
  final String key; // Clé exacte dans LSG.json (Ex: 'Genesis', 'I Samuel', 'Revelation of John')
  final String frenchName; // Ex: 'Genèse', '1 Samuel', 'Apocalypse'
  final String testament; // 'OT' ou 'NT'
  final int chapterCount;
  final String voiceId; // 'flora' | 'ketsia' | 'ruth' | 'kanne'
  final String voiceName; // 'Soeur Flora' | 'Soeur Ketsia' | 'Soeur Ruth' | 'Frère Kanne'

  LocalBibleBook({
    required this.key,
    required this.frenchName,
    required this.testament,
    required this.chapterCount,
    this.voiceId = 'kanne',
    this.voiceName = 'Frère Kanne',
  });
}

class LocalBibleVerse {
  final int number;
  final String text;

  LocalBibleVerse({required this.number, required this.text});
}

class BibleLocalService {
  static final BibleLocalService _instance = BibleLocalService._internal();
  factory BibleLocalService() => _instance;
  BibleLocalService._internal();

  Map<String, dynamic>? _bibleData;
  Map<String, Map<String, String>> _voiceByBook = {};
  List<LocalBibleBook>? _cachedBooks;

  // Alias rétro-compatibles (anciennes clés anglaises -> clés exactes de LSG.json)
  static const Map<String, String> _legacyAliases = {
    '1 Samuel': 'I Samuel',
    '2 Samuel': 'II Samuel',
    '1 Kings': 'I Kings',
    '2 Kings': 'II Kings',
    '1 Chronicles': 'I Chronicles',
    '2 Chronicles': 'II Chronicles',
    'Song of Songs': 'Song of Solomon',
    '1 Corinthians': 'I Corinthians',
    '2 Corinthians': 'II Corinthians',
    '1 Thessalonians': 'I Thessalonians',
    '2 Thessalonians': 'II Thessalonians',
    '1 Timothy': 'I Timothy',
    '2 Timothy': 'II Timothy',
    '1 Peter': 'I Peter',
    '2 Peter': 'II Peter',
    '1 John': 'I John',
    '2 John': 'II John',
    '3 John': 'III John',
    'Revelation': 'Revelation of John',
  };

  // Dictionnaire exact des 66 livres aligné 1:1 avec les clés de assets/bible/LSG.json
  static const Map<String, Map<String, String>> _bookMetadata = {
    'Genesis': {'fr': 'Genèse', 'testament': 'OT'},
    'Exodus': {'fr': 'Exode', 'testament': 'OT'},
    'Leviticus': {'fr': 'Lévitique', 'testament': 'OT'},
    'Numbers': {'fr': 'Nombres', 'testament': 'OT'},
    'Deuteronomy': {'fr': 'Deutéronome', 'testament': 'OT'},
    'Joshua': {'fr': 'Josué', 'testament': 'OT'},
    'Judges': {'fr': 'Juges', 'testament': 'OT'},
    'Ruth': {'fr': 'Ruth', 'testament': 'OT'},
    'I Samuel': {'fr': '1 Samuel', 'testament': 'OT'},
    'II Samuel': {'fr': '2 Samuel', 'testament': 'OT'},
    'I Kings': {'fr': '1 Rois', 'testament': 'OT'},
    'II Kings': {'fr': '2 Rois', 'testament': 'OT'},
    'I Chronicles': {'fr': '1 Chroniques', 'testament': 'OT'},
    'II Chronicles': {'fr': '2 Chroniques', 'testament': 'OT'},
    'Ezra': {'fr': 'Esdras', 'testament': 'OT'},
    'Nehemiah': {'fr': 'Néhémie', 'testament': 'OT'},
    'Esther': {'fr': 'Esther', 'testament': 'OT'},
    'Job': {'fr': 'Job', 'testament': 'OT'},
    'Psalms': {'fr': 'Psaumes', 'testament': 'OT'},
    'Proverbs': {'fr': 'Proverbes', 'testament': 'OT'},
    'Ecclesiastes': {'fr': 'Ecclésiaste', 'testament': 'OT'},
    'Song of Solomon': {'fr': 'Cantique des Cantiques', 'testament': 'OT'},
    'Isaiah': {'fr': 'Ésaïe', 'testament': 'OT'},
    'Jeremiah': {'fr': 'Jérémie', 'testament': 'OT'},
    'Lamentations': {'fr': 'Lamentations', 'testament': 'OT'},
    'Ezekiel': {'fr': 'Ézéchiel', 'testament': 'OT'},
    'Daniel': {'fr': 'Daniel', 'testament': 'OT'},
    'Hosea': {'fr': 'Osée', 'testament': 'OT'},
    'Joel': {'fr': 'Joël', 'testament': 'OT'},
    'Amos': {'fr': 'Amos', 'testament': 'OT'},
    'Obadiah': {'fr': 'Abdias', 'testament': 'OT'},
    'Jonah': {'fr': 'Jonas', 'testament': 'OT'},
    'Micah': {'fr': 'Michée', 'testament': 'OT'},
    'Nahum': {'fr': 'Nahum', 'testament': 'OT'},
    'Habakkuk': {'fr': 'Habacuc', 'testament': 'OT'},
    'Zephaniah': {'fr': 'Sophonie', 'testament': 'OT'},
    'Haggai': {'fr': 'Aggée', 'testament': 'OT'},
    'Zechariah': {'fr': 'Zacharie', 'testament': 'OT'},
    'Malachi': {'fr': 'Malachie', 'testament': 'OT'},
    'Matthew': {'fr': 'Matthieu', 'testament': 'NT'},
    'Mark': {'fr': 'Marc', 'testament': 'NT'},
    'Luke': {'fr': 'Luc', 'testament': 'NT'},
    'John': {'fr': 'Jean', 'testament': 'NT'},
    'Acts': {'fr': 'Actes des Apôtres', 'testament': 'NT'},
    'Romans': {'fr': 'Romains', 'testament': 'NT'},
    'I Corinthians': {'fr': '1 Corinthiens', 'testament': 'NT'},
    'II Corinthians': {'fr': '2 Corinthiens', 'testament': 'NT'},
    'Galatians': {'fr': 'Galates', 'testament': 'NT'},
    'Ephesians': {'fr': 'Éphésiens', 'testament': 'NT'},
    'Philippians': {'fr': 'Philippiens', 'testament': 'NT'},
    'Colossians': {'fr': 'Colossiens', 'testament': 'NT'},
    'I Thessalonians': {'fr': '1 Thessaloniciens', 'testament': 'NT'},
    'II Thessalonians': {'fr': '2 Thessaloniciens', 'testament': 'NT'},
    'I Timothy': {'fr': '1 Timothée', 'testament': 'NT'},
    'II Timothy': {'fr': '2 Timothée', 'testament': 'NT'},
    'Titus': {'fr': 'Tite', 'testament': 'NT'},
    'Philemon': {'fr': 'Philémon', 'testament': 'NT'},
    'Hebrews': {'fr': 'Hébreux', 'testament': 'NT'},
    'James': {'fr': 'Jacques', 'testament': 'NT'},
    'I Peter': {'fr': '1 Pierre', 'testament': 'NT'},
    'II Peter': {'fr': '2 Pierre', 'testament': 'NT'},
    'I John': {'fr': '1 Jean', 'testament': 'NT'},
    'II John': {'fr': '2 Jean', 'testament': 'NT'},
    'III John': {'fr': '3 Jean', 'testament': 'NT'},
    'Jude': {'fr': 'Jude', 'testament': 'NT'},
    'Revelation of John': {'fr': 'Apocalypse', 'testament': 'NT'},
  };

  static String normalizeBookKey(String rawKey) => _legacyAliases[rawKey] ?? rawKey;

  /// Charge LSG.json et la carte des 4 voix (12/12/12/30) en mémoire locale
  Future<void> init() async {
    if (_bibleData == null) {
      try {
        final jsonString = await rootBundle.loadString('assets/bible/LSG.json');
        _bibleData = jsonDecode(jsonString) as Map<String, dynamic>;
      } catch (_) {
        _bibleData = {};
      }
    }

    if (_voiceByBook.isEmpty) {
      try {
        final mapStr = await rootBundle.loadString('assets/bible/bible_voice_map.json');
        final decoded = jsonDecode(mapStr) as Map<String, dynamic>;
        final books = decoded['books'] as List<dynamic>? ?? [];
        for (final item in books) {
          final m = item as Map<String, dynamic>;
          final bKey = m['book_key'] as String? ?? '';
          if (bKey.isNotEmpty) {
            _voiceByBook[bKey] = {
              'voice_id': m['voice_id'] as String? ?? 'kanne',
              'voice_name': m['voice_name'] as String? ?? 'Frère Kanne',
            };
          }
        }
      } catch (_) {}
    }
  }

  static const String _prefBookKey = 'eecc_bible_last_book';
  static const String _prefChapterKey = 'eecc_bible_last_chapter';

  Future<void> saveReadingPosition(String bookKey, int chapter) async {
    try {
      final prefs = await SharedPreferences.getInstance();
      await prefs.setString(_prefBookKey, normalizeBookKey(bookKey));
      await prefs.setInt(_prefChapterKey, chapter);
    } catch (_) {}
  }

  Future<Map<String, dynamic>> getLastReadingPosition() async {
    try {
      final prefs = await SharedPreferences.getInstance();
      final rawBook = prefs.getString(_prefBookKey);
      final chapter = prefs.getInt(_prefChapterKey);
      if (rawBook != null && chapter != null) {
        return {'book': normalizeBookKey(rawBook), 'chapter': chapter};
      }
    } catch (_) {}
    return {'book': 'Genesis', 'chapter': 1};
  }

  Future<List<LocalBibleBook>> getBooks() async {
    if (_cachedBooks != null) return _cachedBooks!;
    await init();

    final booksObj = _bibleData?['books'] as Map<String, dynamic>? ?? {};
    final List<LocalBibleBook> result = [];

    _bookMetadata.forEach((key, meta) {
      final chaptersObj = booksObj[key] as Map<String, dynamic>?;
      final count = chaptersObj?.keys.length ?? 1;
      final voice = _voiceByBook[key];

      result.add(
        LocalBibleBook(
          key: key,
          frenchName: meta['fr'] ?? key,
          testament: meta['testament'] ?? 'OT',
          chapterCount: count,
          voiceId: voice?['voice_id'] ?? 'kanne',
          voiceName: voice?['voice_name'] ?? 'Frère Kanne',
        ),
      );
    });

    _cachedBooks = result;
    return result;
  }

  Future<List<LocalBibleVerse>> getVerses(String bookKey, int chapter) async {
    await init();
    final canonicalKey = normalizeBookKey(bookKey);
    final booksObj = _bibleData?['books'] as Map<String, dynamic>? ?? {};
    final bookData = booksObj[canonicalKey] as Map<String, dynamic>?;
    final chapterData = bookData?[chapter.toString()] as Map<String, dynamic>?;

    if (chapterData == null) {
      return [
        LocalBibleVerse(number: 1, text: 'Texte biblique indisponible pour ce chapitre.'),
      ];
    }

    final List<LocalBibleVerse> verses = [];
    final keys = chapterData.keys.map((k) => int.tryParse(k) ?? 0).toList()..sort();

    for (final num in keys) {
      final text = chapterData[num.toString()] as String? ?? '';
      verses.add(LocalBibleVerse(number: num, text: text));
    }

    return verses;
  }

  Future<List<Map<String, dynamic>>> search(String query, {int limit = 40}) async {
    if (query.trim().length < 3) return [];
    await init();

    final booksObj = _bibleData?['books'] as Map<String, dynamic>? ?? {};
    final List<Map<String, dynamic>> matches = [];
    final lowerQuery = query.toLowerCase();

    for (final entry in _bookMetadata.entries) {
      final bookKey = entry.key;
      final frName = entry.value['fr'] ?? bookKey;
      final chapters = booksObj[bookKey] as Map<String, dynamic>?;

      if (chapters != null) {
        for (final chEntry in chapters.entries) {
          final chNum = chEntry.key;
          final verses = chEntry.value as Map<String, dynamic>?;

          if (verses != null) {
            for (final vEntry in verses.entries) {
              final vNum = vEntry.key;
              final text = vEntry.value.toString();

              if (text.toLowerCase().contains(lowerQuery)) {
                matches.add({
                  'reference': '$frName $chNum:$vNum',
                  'bookKey': bookKey,
                  'chapter': int.tryParse(chNum) ?? 1,
                  'verse': int.tryParse(vNum) ?? 1,
                  'text': text,
                });

                if (matches.length >= limit) return matches;
              }
            }
          }
        }
      }
    }

    return matches;
  }
}
