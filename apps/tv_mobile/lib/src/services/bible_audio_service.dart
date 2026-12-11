import 'dart:async';
import 'dart:io';
import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_tts/flutter_tts.dart';
import 'package:just_audio/just_audio.dart';
import 'package:path_provider/path_provider.dart';
import 'bible_local_service.dart';

/// Service de lecture audio hors-ligne de la Bible :
///   - Utilise les chapitres audio pré-générés (.ogg clonés des 4 voix EECC)
///     s'ils sont présents en stockage local ou dans les assets.
///   - Bascule automatiquement sur une lecture vocale hors-ligne (TTS système)
///     si le pack cloné du chapitre n'est pas encore embarqué sur l'appareil.
///   - Gère la vitesse (0.75x à 2.0x) et la minuterie d'arrêt (20m..3h + personnalisé).
class BibleAudioService extends ChangeNotifier {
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

  bool get isPlaying => _isPlaying;
  bool get usingClonedAudio => _usingClonedAudio;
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
    _activeBookKey = book.key;
    _activeChapter = chapter;
    _activeVoiceName = book.voiceName;
    _currentVerses = verses;
    _activeVerseIndex = 0;

    final filePath = await _findOfflineClonedFile(book.voiceId, book.key, chapter);
    if (filePath != null) {
      _usingClonedAudio = true;
      await _player.setFilePath(filePath);
      await _player.setSpeed(_speed);
      _isPlaying = true;
      notifyListeners();
      await _player.play();
      return;
    }

    final assetPath = 'assets/bible/audio/${book.voiceId}/${book.key}/$chapter.ogg';
    if (await _assetExists(assetPath)) {
      _usingClonedAudio = true;
      await _player.setAsset(assetPath);
      await _player.setSpeed(_speed);
      _isPlaying = true;
      notifyListeners();
      await _player.play();
      return;
    }

    // Repli vocal hors-ligne sur l'appareil (zéro blocage hors connexion)
    _usingClonedAudio = false;
    await _tts.setLanguage('fr-FR');
    await _tts.setSpeechRate((0.46 * _speed).clamp(0.25, 0.95));
    await _tts.setPitch(book.voiceId == 'kanne' ? 0.92 : 1.06);
    _isPlaying = true;
    notifyListeners();
    await _speakCurrentVerse();
  }

  Future<void> _speakCurrentVerse() async {
    if (!_isPlaying || _activeVerseIndex >= _currentVerses.length) return;
    _ttsBusy = true;
    final verse = _currentVerses[_activeVerseIndex];
    await _tts.speak('${verse.number}. ${verse.text}');
  }

  Future<void> togglePauseResume() async {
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
      final dir = await getApplicationDocumentsDirectory();
      final candidate = File('${dir.path}/bible_audio/$voiceId/$bookKey/$chapter.ogg');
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
