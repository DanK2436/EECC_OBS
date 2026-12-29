import 'dart:async';
import 'dart:io';
import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_tts/flutter_tts.dart';
import 'package:just_audio/just_audio.dart';
import 'package:path_provider/path_provider.dart';
import '../constants/config.dart';
import 'bible_local_service.dart';

/// D'où vient la voix qui lit le chapitre en cours.
enum BibleAudioSource {
  /// Rien n'est lu.
  none,

  /// Téléchargement du chapitre lu par la voix EECC clonée.
  downloading,

  /// Chapitre lu par la voix EECC clonée (Sœur Flora, Ketsia, Ruth ou Frère Kanne).
  eeccVoice,

  /// Voix de synthèse du téléphone : le chapitre cloné n'est pas disponible
  /// (pas encore généré, ou pas de connexion pour le télécharger).
  deviceVoice,
}

/// Service de lecture audio de la Bible :
///   1. Chapitre déjà téléchargé sur le téléphone (écoute hors-ligne).
///   2. Chapitre embarqué dans les assets de l'application.
///   3. Téléchargement depuis le bucket Supabase « bible-audio »
///      (fichiers produits par scripts/clone_bible_voices.py), puis conservation
///      sur le téléphone pour les écoutes suivantes, même hors-ligne.
///   4. Sinon, voix de synthèse du téléphone, signalée comme telle à l'écran.
/// Gère aussi la vitesse (0.75x à 2.0x) et la minuterie d'arrêt.
class BibleAudioService extends ChangeNotifier {
  static const String bibleAudioBucket = 'bible-audio';

  /// Format des chapitres lus par les voix EECC (WAV PCM 16 bits mono 24 kHz),
  /// tel que produit par scripts/clone_bible_voices.py.
  static const String chapterExtension = 'wav';
  static final BibleAudioService _instance = BibleAudioService._internal();
  factory BibleAudioService() => _instance;
  BibleAudioService._internal() {
    _initPlayers();
  }

  final AudioPlayer _player = AudioPlayer();
  final FlutterTts _tts = FlutterTts();

  bool _isPlaying = false;
  bool _usingClonedAudio = false;
  double _speed = 1.0;
  Duration _sleepRemaining = Duration.zero;
  Timer? _sleepTicker;
  String? _activeBookKey;
  int? _activeChapter;
  String _activeVoiceName = '';
  int _activeVerseIndex = 0;
  List<LocalBibleVerse> _currentVerses = [];
  bool _ttsBusy = false;
  BibleAudioSource _source = BibleAudioSource.none;
  // Incrémenté à chaque nouvelle lecture : une lecture lancée pendant un
  // téléchargement annule l'ancienne au lieu de la jouer en retard.
  int _playToken = 0;
  bool _downloadingBook = false;
  int _bookDownloadDone = 0;
  int _bookDownloadTotal = 0;

  bool get isPlaying => _isPlaying;
  bool get usingClonedAudio => _usingClonedAudio;
  BibleAudioSource get source => _source;
  bool get isDownloadingBook => _downloadingBook;
  int get bookDownloadDone => _bookDownloadDone;
  int get bookDownloadTotal => _bookDownloadTotal;
  double get speed => _speed;
  Duration get sleepRemaining => _sleepRemaining;
  bool get hasSleepTimer => _sleepRemaining > Duration.zero;
  String? get activeBookKey => _activeBookKey;
  int? get activeChapter => _activeChapter;
  String get activeVoiceName => _activeVoiceName;
  int get activeVerseIndex => _activeVerseIndex;

  VoidCallback? onChapterCompleted;

  void _initPlayers() {
    _player.playerStateStream.listen((state) {
      if (state.processingState == ProcessingState.completed && _isPlaying && _usingClonedAudio) {
        _isPlaying = false;
        notifyListeners();
        onChapterCompleted?.call();
      }
    });

    _tts.setCompletionHandler(() async {
      if (!_isPlaying || _usingClonedAudio) {
        _ttsBusy = false;
        return;
      }
      if (_activeVerseIndex + 1 < _currentVerses.length) {
        _activeVerseIndex++;
        notifyListeners();
        await _speakCurrentVerse();
      } else {
        _ttsBusy = false;
        _isPlaying = false;
        notifyListeners();
        onChapterCompleted?.call();
      }
    });
  }

  Future<void> playChapter({
    required LocalBibleBook book,
    required int chapter,
    required List<LocalBibleVerse> verses,
  }) async {
    await stop(clearSelection: false);
    final token = ++_playToken;
    _activeBookKey = book.key;
    _activeChapter = chapter;
    _activeVoiceName = book.voiceName;
    _currentVerses = verses;
    _activeVerseIndex = 0;

    var filePath = await _findOfflineClonedFile(book.voiceId, book.key, chapter);
    if (token != _playToken) return;
    if (filePath != null) {
      await _playClonedFile(filePath);
      return;
    }

    final assetPath = 'assets/bible/audio/${book.voiceId}/${book.key}/$chapter.$chapterExtension';
    if (await _assetExists(assetPath)) {
      if (token != _playToken) return;
      _usingClonedAudio = true;
      _source = BibleAudioSource.eeccVoice;
      await _player.setAsset(assetPath);
      await _player.setSpeed(_speed);
      _isPlaying = true;
      notifyListeners();
      await _player.play();
      return;
    }

    _source = BibleAudioSource.downloading;
    notifyListeners();
    filePath = await downloadChapter(book.voiceId, book.key, chapter);
    if (token != _playToken) return;
    if (filePath != null) {
      await _playClonedFile(filePath);
      return;
    }

    // Repli : voix de synthèse du téléphone (chapitre cloné indisponible)
    _usingClonedAudio = false;
    _source = BibleAudioSource.deviceVoice;
    await _tts.setLanguage('fr-FR');
    await _tts.setSpeechRate((0.46 * _speed).clamp(0.25, 0.95));
    await _tts.setPitch(book.voiceId == 'kanne' ? 0.92 : 1.06);
    _isPlaying = true;
    notifyListeners();
    await _speakCurrentVerse();
  }

  Future<void> _playClonedFile(String filePath) async {
    _usingClonedAudio = true;
    _source = BibleAudioSource.eeccVoice;
    await _player.setFilePath(filePath);
    await _player.setSpeed(_speed);
    _isPlaying = true;
    notifyListeners();
    await _player.play();
  }

  Future<File> _localChapterFile(String voiceId, String bookKey, int chapter) async {
    final dir = await getApplicationDocumentsDirectory();
    return File('${dir.path}/bible_audio/$voiceId/$bookKey/$chapter.$chapterExtension');
  }

  /// Télécharge un chapitre lu par la voix EECC et le garde sur le téléphone.
  /// Renvoie le chemin local, ou null si le chapitre n'est pas (encore) publié
  /// ou si le téléphone est hors connexion.
  Future<String?> downloadChapter(String voiceId, String bookKey, int chapter) async {
    final client = HttpClient()..connectionTimeout = const Duration(seconds: 10);
    try {
      final target = await _localChapterFile(voiceId, bookKey, chapter);
      if (await target.exists()) return target.path;

      final objectPath =
          [voiceId, bookKey, '$chapter.$chapterExtension'].map(Uri.encodeComponent).join('/');
      final uri = Uri.parse(
        '${EeccConfig.supabaseUrl}/storage/v1/object/public/$bibleAudioBucket/$objectPath',
      );
      final request = await client.getUrl(uri);
      final response = await request.close().timeout(const Duration(seconds: 20));
      if (response.statusCode != 200) {
        await response.drain<void>();
        return null;
      }

      // Écriture dans un fichier temporaire puis renommage : un téléchargement
      // interrompu ne laisse jamais un chapitre tronqué.
      await target.parent.create(recursive: true);
      final partial = File('${target.path}.part');
      final sink = partial.openWrite();
      await response.pipe(sink);
      if (await partial.length() == 0) {
        await partial.delete();
        return null;
      }
      await partial.rename(target.path);
      return target.path;
    } catch (e) {
      debugPrint('Bible audio : téléchargement impossible ($voiceId/$bookKey/$chapter) : $e');
      return null;
    } finally {
      client.close(force: true);
    }
  }

  /// Télécharge tous les chapitres d'un livre pour l'écoute hors-ligne.
  /// Renvoie le nombre de chapitres disponibles sur le téléphone à la fin.
  Future<int> downloadBook(LocalBibleBook book) async {
    if (_downloadingBook) return _bookDownloadDone;
    _downloadingBook = true;
    _bookDownloadDone = 0;
    _bookDownloadTotal = book.chapterCount;
    notifyListeners();
    try {
      for (var ch = 1; ch <= book.chapterCount; ch++) {
        if (await downloadChapter(book.voiceId, book.key, ch) != null) {
          _bookDownloadDone++;
          notifyListeners();
        }
      }
    } finally {
      _downloadingBook = false;
      notifyListeners();
    }
    return _bookDownloadDone;
  }

  /// Texte d'un verset tel qu'il est lu : sans la référence hébraïque, ex. « (7:26) ».
  @visibleForTesting
  static String spokenText(String verse) => verse
      .replaceAll(RegExp(r'\(?\b\d+\s*:\s*\d+[a-z]?\b\)?'), ' ')
      .replaceAll(RegExp(r'[\[\]]'), '')
      .replaceAll(RegExp(r'\s+'), ' ')
      .trim();

  Future<void> _speakCurrentVerse() async {
    if (!_isPlaying || _activeVerseIndex >= _currentVerses.length) return;
    _ttsBusy = true;
    final verse = _currentVerses[_activeVerseIndex];
    // Seul le texte est lu : le numéro du verset n'est pas prononcé.
    await _tts.speak(spokenText(verse.text));
  }

  Future<void> togglePauseResume() async {
    // Pendant le téléchargement de la voix EECC, ne pas lancer la voix du
    // téléphone en parallèle : la lecture démarrera à la fin du téléchargement.
    if (_source == BibleAudioSource.downloading) return;
    if (_isPlaying) {
      _isPlaying = false;
      if (_usingClonedAudio) {
        await _player.pause();
      } else {
        await _tts.stop();
        _ttsBusy = false;
      }
      notifyListeners();
    } else if (_activeBookKey != null && _currentVerses.isNotEmpty) {
      _isPlaying = true;
      notifyListeners();
      if (_usingClonedAudio) {
        await _player.play();
      } else {
        await _speakCurrentVerse();
      }
    }
  }

  Future<void> setSpeed(double newSpeed) async {
    _speed = newSpeed.clamp(0.75, 2.0);
    await _player.setSpeed(_speed);
    await _tts.setSpeechRate((0.46 * _speed).clamp(0.25, 0.95));
    notifyListeners();
  }

  void setSleepTimer(Duration? duration) {
    _sleepTicker?.cancel();
    _sleepTicker = null;

    if (duration == null || duration <= Duration.zero) {
      _sleepRemaining = Duration.zero;
      notifyListeners();
      return;
    }

    _sleepRemaining = duration;
    notifyListeners();
    _sleepTicker = Timer.periodic(const Duration(seconds: 1), (timer) async {
      if (_sleepRemaining <= const Duration(seconds: 1)) {
        timer.cancel();
        _sleepTicker = null;
        _sleepRemaining = Duration.zero;
        await stop(clearSelection: false);
        notifyListeners();
      } else {
        _sleepRemaining -= const Duration(seconds: 1);
        notifyListeners();
      }
    });
  }

  Future<void> stop({bool clearSelection = true}) async {
    _isPlaying = false;
    _playToken++;
    _source = BibleAudioSource.none;
    if (_player.playing) {
      await _player.stop();
    }
    if (_ttsBusy) {
      await _tts.stop();
      _ttsBusy = false;
    }
    if (clearSelection) {
      _activeBookKey = null;
      _activeChapter = null;
    }
    notifyListeners();
  }

  Future<String?> _findOfflineClonedFile(String voiceId, String bookKey, int chapter) async {
    try {
      final candidate = await _localChapterFile(voiceId, bookKey, chapter);
      if (await candidate.exists()) return candidate.path;
    } catch (_) {}
    return null;
  }

  Future<bool> _assetExists(String assetPath) async {
    try {
      await rootBundle.load(assetPath);
      return true;
    } catch (_) {
      return false;
    }
  }

  @override
  void dispose() {
    _sleepTicker?.cancel();
    _player.dispose();
    _tts.stop();
    super.dispose();
  }
}
