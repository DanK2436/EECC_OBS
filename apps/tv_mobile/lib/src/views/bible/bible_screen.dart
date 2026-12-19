import 'package:flutter/material.dart';
import 'package:share_plus/share_plus.dart';
import '../../constants/colors.dart';
import '../../constants/typography.dart';
import '../../services/bible_audio_service.dart';
import '../../services/bible_local_service.dart';
import '../../services/bible_sync_service.dart';

class BibleScreen extends StatefulWidget {
  const BibleScreen({super.key});

  @override
  State<BibleScreen> createState() => _BibleScreenState();
}

class _BibleScreenState extends State<BibleScreen> {
  final BibleLocalService _bibleService = BibleLocalService();
  final BibleAudioService _audioService = BibleAudioService();
  final BibleSyncService _syncService = BibleSyncService();

  List<LocalBibleBook> _books = [];
  LocalBibleBook? _selectedBook;
  int _selectedChapter = 1;
  List<LocalBibleVerse> _verses = [];
  bool _isLoading = true;
  double _fontSize = 18.0;

  static const List<Map<String, dynamic>> _highlightPalette = [
    {'name': 'Jaune', 'hex': '#FEF08A'},
    {'name': 'Vert', 'hex': '#BBF7D0'},
    {'name': 'Bleu ciel', 'hex': '#BAE6FD'},
    {'name': 'Rose', 'hex': '#FBCFE8'},
    {'name': 'Orange', 'hex': '#FED7AA'},
    {'name': 'Violet', 'hex': '#E9D5FF'},
  ];

  @override
  void initState() {
    super.initState();
    _audioService.addListener(_onServiceUpdate);
    _syncService.addListener(_onServiceUpdate);
    _audioService.onChapterCompleted = _handleChapterFinished;
    _loadInitialData();
  }

  @override
  void dispose() {
    _audioService.removeListener(_onServiceUpdate);
    _syncService.removeListener(_onServiceUpdate);
    if (_audioService.onChapterCompleted == _handleChapterFinished) {
      _audioService.onChapterCompleted = null;
    }
    super.dispose();
  }

  void _onServiceUpdate() {
    if (mounted) setState(() {});
  }

  /// Dit honnêtement qui lit : la voix EECC, ou la voix du téléphone en repli.
  String _voiceLabel() {
    final book = _selectedBook!;
    final isCurrent = _audioService.activeBookKey == book.key && _audioService.activeChapter == _selectedChapter;
    if (isCurrent) {
      switch (_audioService.source) {
        case BibleAudioSource.downloading:
          return 'Téléchargement de la voix ${book.voiceName}…';
        case BibleAudioSource.eeccVoice:
          return 'Lu par ${book.voiceName}';
        case BibleAudioSource.deviceVoice:
          return 'Voix du téléphone (voix ${book.voiceName} pas encore disponible)';
        case BibleAudioSource.none:
          break;
      }
    }
    return 'Voix : ${book.voiceName}';
  }

  Future<void> _downloadSelectedBook() async {
    final book = _selectedBook;
    if (book == null) return;
    final messenger = ScaffoldMessenger.of(context);
    final count = await _audioService.downloadBook(book);
    if (!mounted) return;
    messenger.showSnackBar(
      SnackBar(
        content: Text(
          count == book.chapterCount
              ? '${book.frenchName} : ${book.chapterCount} chapitres disponibles hors-ligne (voix ${book.voiceName}).'
              : count == 0
                  ? 'La voix ${book.voiceName} n\'est pas encore disponible pour ${book.frenchName}, ou pas de connexion.'
                  : '${book.frenchName} : $count/${book.chapterCount} chapitres téléchargés.',
        ),
      ),
    );
  }

  void _handleChapterFinished() {
    if (!mounted || _selectedBook == null) return;
    if (_selectedChapter < _selectedBook!.chapterCount) {
      _goToBookChapter(_selectedBook!, _selectedChapter + 1, autoPlay: true);
    }
  }

  Future<void> _loadInitialData() async {
    await _syncService.init();
    final books = await _bibleService.getBooks();
    final lastPosition = await _bibleService.getLastReadingPosition();
    final savedBookKey = lastPosition['book'] as String? ?? 'Genesis';
    final savedChapter = lastPosition['chapter'] as int? ?? 1;

    if (mounted) {
      setState(() {
        _books = books;
        _selectedBook = books.firstWhere(
          (b) => b.key == savedBookKey,
          orElse: () => books.first,
        );
        _selectedChapter = savedChapter.clamp(1, _selectedBook?.chapterCount ?? 1);
      });
      await _loadVerses();
    }
  }

  Future<void> _loadVerses({bool autoPlay = false}) async {
    if (_selectedBook == null) return;
    final verses = await _bibleService.getVerses(_selectedBook!.key, _selectedChapter);
    await _bibleService.saveReadingPosition(_selectedBook!.key, _selectedChapter);
    if (mounted) {
      setState(() {
        _verses = verses;
        _isLoading = false;
      });
      if (autoPlay) {
        await _audioService.playChapter(
          book: _selectedBook!,
          chapter: _selectedChapter,
          verses: verses,
        );
      }
    }
  }

  Future<void> _goToBookChapter(LocalBibleBook book, int chapter, {bool autoPlay = false}) async {
    setState(() {
      _selectedBook = book;
      _selectedChapter = chapter.clamp(1, book.chapterCount);
      _isLoading = true;
    });
    await _loadVerses(autoPlay: autoPlay);
  }

  void _openSearchDialog() {
    showDialog(
      context: context,
      builder: (context) => _BibleSearchDialog(
        onSelectResult: (bookKey, chapter) {
          final book = _books.firstWhere((b) => b.key == bookKey, orElse: () => _books.first);
          _goToBookChapter(book, chapter);
        },
      ),
    );
  }

  void _openBookmarksAndHighlights() {
    showModalBottomSheet(
      context: context,
      isScrollControlled: true,
      backgroundColor: EeccColors.surface,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.vertical(top: Radius.circular(20)),
      ),
      builder: (ctx) {
        return DefaultTabController(
          length: 2,
          child: SizedBox(
            height: MediaQuery.of(context).size.height * 0.65,
            child: Column(
              children: [
                const SizedBox(height: 10),
                Container(
                  width: 42,
                  height: 4,
                  decoration: BoxDecoration(
                    color: EeccColors.border,
                    borderRadius: BorderRadius.circular(2),
                  ),
                ),
                const SizedBox(height: 8),
                const TabBar(
                  labelColor: EeccColors.primary,
                  unselectedLabelColor: EeccColors.textSecondary,
                  indicatorColor: EeccColors.primary,
                  tabs: [
                    Tab(text: 'Favoris'),
                    Tab(text: 'Surlignages'),
                  ],
                ),
                Expanded(
                  child: TabBarView(
                    children: [
                      _syncService.bookmarks.isEmpty
                          ? const Center(child: Text('Aucun verset en favori pour le moment.', style: TextStyle(color: EeccColors.textSecondary)))
                          : ListView.separated(
                              padding: const EdgeInsets.all(14),
                              itemCount: _syncService.bookmarks.length,
                              separatorBuilder: (_, __) => const Divider(height: 1),
                              itemBuilder: (_, i) {
                                final bm = _syncService.bookmarks[i];
                                final book = _books.firstWhere((b) => b.key == bm.book, orElse: () => _books.first);
                                return ListTile(
                                  leading: const Icon(Icons.bookmark_rounded, color: EeccColors.primary),
                                  title: Text('${book.frenchName} ${bm.chapter}:${bm.verse}', style: const TextStyle(fontWeight: FontWeight.bold)),
                                  subtitle: bm.note != null && bm.note!.isNotEmpty ? Text(bm.note!) : null,
                                  trailing: IconButton(
                                    icon: const Icon(Icons.delete_outline_rounded, color: EeccColors.danger),
                                    onPressed: () {
                                      _syncService.toggleBookmark(bm.book, bm.chapter, bm.verse);
                                      Navigator.pop(ctx);
                                    },
                                  ),
                                  onTap: () {
                                    Navigator.pop(ctx);
                                    _goToBookChapter(book, bm.chapter);
                                  },
                                );
                              },
                            ),
                      _syncService.highlights.isEmpty
                          ? const Center(child: Text('Aucun verset surligné pour le moment.', style: TextStyle(color: EeccColors.textSecondary)))
                          : ListView.separated(
                              padding: const EdgeInsets.all(14),
                              itemCount: _syncService.highlights.length,
                              separatorBuilder: (_, __) => const Divider(height: 1),
                              itemBuilder: (_, i) {
                                final hl = _syncService.highlights[i];
                                final book = _books.firstWhere((b) => b.key == hl.book, orElse: () => _books.first);
                                return ListTile(
                                  leading: CircleAvatar(backgroundColor: hl.color, radius: 14),
                                  title: Text('${book.frenchName} ${hl.chapter}:${hl.verse}', style: const TextStyle(fontWeight: FontWeight.bold)),
                                  trailing: IconButton(
                                    icon: const Icon(Icons.clear_rounded, color: EeccColors.slate),
                                    onPressed: () {
                                      _syncService.setHighlight(hl.book, hl.chapter, hl.verse, null);
                                      Navigator.pop(ctx);
                                    },
                                  ),
                                  onTap: () {
                                    Navigator.pop(ctx);
                                    _goToBookChapter(book, hl.chapter);
                                  },
                                );
                              },
                            ),
                    ],
                  ),
                ),
              ],
            ),
          ),
        );
      },
    );
  }

  void _openVerseActions(LocalBibleVerse verse) {
    if (_selectedBook == null) return;
    final book = _selectedBook!;
    final isFav = _syncService.isBookmarked(book.key, _selectedChapter, verse.number);
    final currentHl = _syncService.highlightFor(book.key, _selectedChapter, verse.number);

    showModalBottomSheet(
      context: context,
      backgroundColor: EeccColors.surface,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.vertical(top: Radius.circular(20)),
      ),
      builder: (ctx) => Padding(
        padding: const EdgeInsets.fromLTRB(20, 14, 20, 26),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Text(
                  '${book.frenchName} $_selectedChapter:${verse.number}',
                  style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 16, color: EeccColors.primary),
                ),
                const Spacer(),
                IconButton(
                  icon: Icon(
                    isFav ? Icons.bookmark_rounded : Icons.bookmark_border_rounded,
                    color: isFav ? EeccColors.primary : EeccColors.slate,
                  ),
                  onPressed: () async {
                    await _syncService.toggleBookmark(book.key, _selectedChapter, verse.number);
                    if (ctx.mounted) Navigator.pop(ctx);
                  },
                ),
                IconButton(
                  icon: const Icon(Icons.share_rounded, color: EeccColors.slate),
                  onPressed: () {
                    Navigator.pop(ctx);
                    Share.share('${book.frenchName} $_selectedChapter:${verse.number}\n"${verse.text}" — Bible LSG (EECC TV)');
                  },
                ),
              ],
            ),
            const SizedBox(height: 6),
            Text(
              verse.text,
              maxLines: 3,
              overflow: TextOverflow.ellipsis,
              style: const TextStyle(fontSize: 13, color: EeccColors.textSecondary),
            ),
            const SizedBox(height: 16),
            const Text('Couleur de surlignage :', style: TextStyle(fontWeight: FontWeight.w600, fontSize: 13)),
            const SizedBox(height: 10),
            Row(
              children: [
                ..._highlightPalette.map((item) {
                  final hex = item['hex'] as String;
                  final color = Color(int.parse('FF${hex.replaceFirst('#', '')}', radix: 16));
                  final selected = currentHl?.colorHex.toUpperCase() == hex.toUpperCase();
                  return GestureDetector(
                    onTap: () async {
                      await _syncService.setHighlight(book.key, _selectedChapter, verse.number, hex);
                      if (ctx.mounted) Navigator.pop(ctx);
                    },
                    child: Container(
                      width: 34,
                      height: 34,
                      margin: const EdgeInsets.only(right: 10),
                      decoration: BoxDecoration(
                        color: color,
                        shape: BoxShape.circle,
                        border: Border.all(
                          color: selected ? EeccColors.primaryDark : Colors.black26,
                          width: selected ? 2.5 : 1,
                        ),
                      ),
                      child: selected ? const Icon(Icons.check, size: 18, color: Colors.black87) : null,
                    ),
                  );
                }),
                if (currentHl != null)
                  TextButton(
                    onPressed: () async {
                      await _syncService.setHighlight(book.key, _selectedChapter, verse.number, null);
                      if (ctx.mounted) Navigator.pop(ctx);
                    },
                    child: const Text('Effacer'),
                  ),
              ],
            ),
          ],
        ),
      ),
    );
  }

  void _openSleepTimerSheet() {
    final presets = <Map<String, dynamic>>[
      {'label': 'Désactiver la minuterie', 'minutes': 0},
      {'label': '20 minutes', 'minutes': 20},
      {'label': '30 minutes', 'minutes': 30},
      {'label': '45 minutes', 'minutes': 45},
      {'label': '1 heure', 'minutes': 60},
      {'label': '1 heure 30', 'minutes': 90},
      {'label': '1 heure 45', 'minutes': 105},
      {'label': '2 heures', 'minutes': 120},
      {'label': '3 heures', 'minutes': 180},
    ];
    final customController = TextEditingController();

    showModalBottomSheet(
      context: context,
      isScrollControlled: true,
      backgroundColor: EeccColors.surface,
      shape: const RoundedRectangleBorder(
        borderRadius: BorderRadius.vertical(top: Radius.circular(20)),
      ),
      builder: (ctx) => Padding(
        padding: EdgeInsets.only(
          left: 20,
          right: 20,
          top: 16,
          bottom: MediaQuery.of(ctx).viewInsets.bottom + 20,
        ),
        child: SingleChildScrollView(
          child: Column(
            mainAxisSize: MainAxisSize.min,
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              const Text(
                'Minuterie d\'arrêt audio (Bible Hors-Ligne)',
                style: TextStyle(fontWeight: FontWeight.bold, fontSize: 16),
              ),
              const SizedBox(height: 10),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: presets.map((p) {
                  final mins = p['minutes'] as int;
                  return ActionChip(
                    label: Text(p['label'] as String),
                    onPressed: () {
                      _audioService.setSleepTimer(mins == 0 ? null : Duration(minutes: mins));
                      Navigator.pop(ctx);
                    },
                  );
                }).toList(),
              ),
              const SizedBox(height: 14),
              Row(
                children: [
                  Expanded(
                    child: TextField(
                      controller: customController,
                      keyboardType: TextInputType.number,
                      decoration: const InputDecoration(
                        labelText: 'Durée personnalisée (minutes)',
                        border: OutlineInputBorder(),
                        isDense: true,
                      ),
                    ),
                  ),
                  const SizedBox(width: 10),
                  ElevatedButton(
                    onPressed: () {
                      final val = int.tryParse(customController.text.trim());
                      if (val != null && val > 0) {
                        _audioService.setSleepTimer(Duration(minutes: val));
                        Navigator.pop(ctx);
                      }
                    },
                    child: const Text('Activer'),
                  ),
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }

  String _formatDuration(Duration d) {
    final h = d.inHours;
    final m = d.inMinutes.remainder(60).toString().padLeft(2, '0');
    final s = d.inSeconds.remainder(60).toString().padLeft(2, '0');
    return h > 0 ? '${h}h$m:$s' : '$m:$s';
  }

  @override
  Widget build(BuildContext context) {
    final isPlayingCurrentBook = _audioService.isPlaying && _audioService.activeBookKey == _selectedBook?.key && _audioService.activeChapter == _selectedChapter;

    return Scaffold(
      backgroundColor: EeccColors.background,
      appBar: AppBar(
        title: const Text('Bible'),
        actions: [
          IconButton(
            icon: const Icon(Icons.bookmarks_outlined, color: EeccColors.primary),
            tooltip: 'Mes favoris et surlignages',
            onPressed: _openBookmarksAndHighlights,
          ),
          IconButton(
            icon: const Icon(Icons.search_rounded, color: EeccColors.textSecondary),
            tooltip: 'Chercher dans la Bible',
            onPressed: _openSearchDialog,
          ),
          IconButton(
            icon: const Icon(Icons.format_size_rounded, color: EeccColors.textSecondary),
            tooltip: 'Agrandir le texte',
            onPressed: () {
              setState(() {
                _fontSize = _fontSize == 18.0 ? 21.0 : (_fontSize == 21.0 ? 24.0 : 18.0);
              });
            },
          ),
        ],
      ),
      body: _isLoading
          ? const Center(child: CircularProgressIndicator(color: EeccColors.primary))
          : Column(
              children: [
                // Sélecteur Livre / Chapitre + Voix de lecture assignée
                Container(
                  padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
                  color: EeccColors.surface,
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Row(
                        children: [
                          Expanded(
                            child: DropdownButtonHideUnderline(
                              child: DropdownButton<LocalBibleBook>(
                                value: _selectedBook,
                                isExpanded: true,
                                items: _books.map((b) {
                                  return DropdownMenuItem(
                                    value: b,
                                    child: Text(
                                      b.frenchName,
                                      style: const TextStyle(fontWeight: FontWeight.w600, fontSize: 15),
                                    ),
                                  );
                                }).toList(),
                                onChanged: (newBook) {
                                  if (newBook != null) _goToBookChapter(newBook, 1);
                                },
                              ),
                            ),
                          ),
                          const SizedBox(width: 12),
                          Container(
                            padding: const EdgeInsets.symmetric(horizontal: 10),
                            decoration: BoxDecoration(
                              color: EeccColors.background,
                              borderRadius: BorderRadius.circular(8),
                              border: Border.all(color: EeccColors.border),
                            ),
                            child: DropdownButtonHideUnderline(
                              child: DropdownButton<int>(
                                value: _selectedChapter,
                                items: List.generate(
                                  _selectedBook?.chapterCount ?? 1,
                                  (i) => i + 1,
                                ).map((ch) {
                                  return DropdownMenuItem(
                                    value: ch,
                                    child: Text('Ch. $ch', style: const TextStyle(fontWeight: FontWeight.bold)),
                                  );
                                }).toList(),
                                onChanged: (newCh) {
                                  if (newCh != null && _selectedBook != null) {
                                    _goToBookChapter(_selectedBook!, newCh);
                                  }
                                },
                              ),
                            ),
                          ),
                        ],
                      ),
                      if (_selectedBook != null)
                        Padding(
                          padding: const EdgeInsets.only(top: 4),
                          child: Row(
                            children: [
                              const Icon(Icons.record_voice_over_rounded, size: 14, color: EeccColors.primary),
                              const SizedBox(width: 6),
                              Flexible(
                                child: Text(
                                  _voiceLabel(),
                                  overflow: TextOverflow.ellipsis,
                                  style: EeccType.caption(),
                                ),
                              ),
                              const SizedBox(width: 4),
                              _audioService.isDownloadingBook
                                  ? Text(
                                      '${_audioService.bookDownloadDone}/${_audioService.bookDownloadTotal}',
                                      style: EeccType.caption(),
                                    )
                                  : IconButton(
                                      tooltip: 'Télécharger ce livre pour l\'écoute hors-ligne',
                                      visualDensity: VisualDensity.compact,
                                      padding: EdgeInsets.zero,
                                      constraints: const BoxConstraints(minWidth: 28, minHeight: 28),
                                      iconSize: 16,
                                      color: EeccColors.primary,
                                      icon: const Icon(Icons.download_for_offline_rounded),
                                      onPressed: _downloadSelectedBook,
                                    ),
                            ],
                          ),
                        ),
                    ],
                  ),
                ),
                const Divider(height: 1, color: EeccColors.border),

                // Liste des versets (Surlignage & Favoris interactifs)
                Expanded(
                  child: ListView.builder(
                    padding: const EdgeInsets.fromLTRB(20, 20, 20, 24),
                    itemCount: _verses.length + 1,
                    itemBuilder: (context, index) {
                      // En-tête du chapitre : le nom du livre composé en Literata, grand.
                      if (index == 0) {
                        return Padding(
                          padding: const EdgeInsets.only(bottom: 18),
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              Text(
                                _selectedBook != null
                                    ? '${_selectedBook!.frenchName} $_selectedChapter'
                                    : 'Sainte Bible',
                                style: EeccType.scripture(size: 30, weight: FontWeight.w700, height: 1.2),
                              ),
                              const SizedBox(height: 4),
                              Text(
                                'Louis Segond 1910. Touchez un verset pour le surligner ou le garder en favori.',
                                style: EeccType.caption(),
                              ),
                            ],
                          ),
                        );
                      }
                      final verse = _verses[index - 1];
                      final bookKey = _selectedBook?.key ?? 'Genesis';
                      final highlight = _syncService.highlightFor(bookKey, _selectedChapter, verse.number);
                      final isFav = _syncService.isBookmarked(bookKey, _selectedChapter, verse.number);

                      return InkWell(
                        borderRadius: BorderRadius.circular(8),
                        onTap: () => _openVerseActions(verse),
                        onLongPress: () => _openVerseActions(verse),
                        child: Container(
                          margin: const EdgeInsets.only(bottom: 6),
                          padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 4),
                          decoration: BoxDecoration(
                            color: highlight?.color.withOpacity(0.55) ?? Colors.transparent,
                            borderRadius: BorderRadius.circular(8),
                          ),
                          child: Row(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              Expanded(
                                child: RichText(
                                  text: TextSpan(
                                    children: [
                                      // Numéro de verset : petit, en or (couleur de l'Écriture).
                                      TextSpan(
                                        text: '${verse.number} ',
                                        style: EeccType.verseNumber(size: _fontSize * 0.68),
                                      ),
                                      TextSpan(
                                        text: verse.text,
                                        style: EeccType.scripture(size: _fontSize),
                                      ),
                                    ],
                                  ),
                                ),
                              ),
                              if (isFav)
                                const Padding(
                                  padding: EdgeInsets.only(left: 6, top: 4),
                                  child: Icon(Icons.bookmark_rounded, size: 18, color: EeccColors.goldLiturgical),
                                ),
                            ],
                          ),
                        ),
                      );
                    },
                  ),
                ),

                // Barre Audio Hors-Ligne (Play, Vitesse, Minuterie)
                _buildAudioBar(isPlayingCurrentBook),
              ],
            ),
    );
  }

  Widget _buildAudioBar(bool isPlayingCurrentBook) {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
      decoration: BoxDecoration(
        color: EeccColors.surface,
        border: Border(top: BorderSide(color: EeccColors.border)),
      ),
      child: Row(
        children: [
          IconButton(
            tooltip: 'Chapitre précédent',
            icon: const Icon(Icons.skip_previous_rounded, color: EeccColors.textMain),
            onPressed: (_selectedBook != null && _selectedChapter > 1)
                ? () => _goToBookChapter(_selectedBook!, _selectedChapter - 1, autoPlay: _audioService.isPlaying)
                : null,
          ),
          ElevatedButton.icon(
            style: ElevatedButton.styleFrom(
              backgroundColor: EeccColors.primary,
              foregroundColor: Colors.white,
              padding: const EdgeInsets.symmetric(horizontal: 14, vertical: 8),
              shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(24)),
            ),
            icon: Icon(isPlayingCurrentBook ? Icons.pause_rounded : Icons.play_arrow_rounded),
            label: Text(isPlayingCurrentBook ? 'Pause' : 'Écouter'),
            onPressed: () async {
              if (_selectedBook == null) return;
              if (_audioService.activeBookKey == _selectedBook!.key &&
                  _audioService.activeChapter == _selectedChapter) {
                await _audioService.togglePauseResume();
              } else {
                await _audioService.playChapter(
                  book: _selectedBook!,
                  chapter: _selectedChapter,
                  verses: _verses,
                );
              }
            },
          ),
          IconButton(
            tooltip: 'Chapitre suivant',
            icon: const Icon(Icons.skip_next_rounded, color: EeccColors.textMain),
            onPressed: (_selectedBook != null && _selectedChapter < _selectedBook!.chapterCount)
                ? () => _goToBookChapter(_selectedBook!, _selectedChapter + 1, autoPlay: _audioService.isPlaying)
                : null,
          ),
          const Spacer(),
          // Vitesse de lecture
          PopupMenuButton<double>(
            tooltip: 'Vitesse de lecture',
            onSelected: (v) => _audioService.setSpeed(v),
            itemBuilder: (_) => [0.75, 1.0, 1.25, 1.5, 1.75, 2.0]
                .map((s) => PopupMenuItem(value: s, child: Text('${s}x')))
                .toList(),
            child: Container(
              padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
              decoration: BoxDecoration(
                color: EeccColors.background,
                borderRadius: BorderRadius.circular(8),
                border: Border.all(color: EeccColors.border),
              ),
              child: Text(
                '${_audioService.speed}x',
                style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 12, color: EeccColors.textMain),
              ),
            ),
          ),
          const SizedBox(width: 8),
          // Minuterie d'arrêt
          InkWell(
            onTap: _openSleepTimerSheet,
            borderRadius: BorderRadius.circular(8),
            child: Container(
              padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 6),
              decoration: BoxDecoration(
                color: _audioService.hasSleepTimer ? EeccColors.primary.withOpacity(0.12) : EeccColors.background,
                borderRadius: BorderRadius.circular(8),
                border: Border.all(color: _audioService.hasSleepTimer ? EeccColors.primary : EeccColors.border),
              ),
              child: Row(
                mainAxisSize: MainAxisSize.min,
                children: [
                  Icon(
                    Icons.timer_outlined,
                    size: 16,
                    color: _audioService.hasSleepTimer ? EeccColors.primary : EeccColors.slate,
                  ),
                  if (_audioService.hasSleepTimer) ...[
                    const SizedBox(width: 4),
                    Text(
                      _formatDuration(_audioService.sleepRemaining),
                      style: const TextStyle(fontSize: 11, fontWeight: FontWeight.bold, color: EeccColors.primary),
                    ),
                  ],
                ],
              ),
            ),
          ),
        ],
      ),
    );
  }
}

class _BibleSearchDialog extends StatefulWidget {
  final Function(String bookKey, int chapter) onSelectResult;

  const _BibleSearchDialog({required this.onSelectResult});

  @override
  State<_BibleSearchDialog> createState() => _BibleSearchDialogState();
}

class _BibleSearchDialogState extends State<_BibleSearchDialog> {
  final TextEditingController _searchController = TextEditingController();
  final BibleLocalService _service = BibleLocalService();
  List<Map<String, dynamic>> _results = [];
  bool _searching = false;

  void _performSearch(String query) async {
    if (query.trim().length < 3) return;
    setState(() => _searching = true);
    final list = await _service.search(query.trim());
    if (mounted) {
      setState(() {
        _results = list;
        _searching = false;
      });
    }
  }

  @override
  Widget build(BuildContext context) {
    return Dialog(
      shape: RoundedRectangleBorder(borderRadius: BorderRadius.circular(16)),
      child: Container(
        padding: const EdgeInsets.all(16),
        height: 480,
        child: Column(
          children: [
            Row(
              children: [
                const Icon(Icons.search_rounded, color: EeccColors.primary),
                const SizedBox(width: 8),
                const Text('Rechercher dans la Bible', style: TextStyle(fontWeight: FontWeight.bold)),
                const Spacer(),
                IconButton(
                  icon: const Icon(Icons.close_rounded),
                  onPressed: () => Navigator.pop(context),
                ),
              ],
            ),
            TextField(
              controller: _searchController,
              autofocus: true,
              decoration: const InputDecoration(
                hintText: 'Mot-clé (ex: foi, amour, grâce...)',
                border: OutlineInputBorder(),
              ),
              onSubmitted: _performSearch,
            ),
            const SizedBox(height: 10),
            if (_searching)
              const Center(child: Padding(padding: EdgeInsets.all(16), child: CircularProgressIndicator()))
            else
              Expanded(
                child: _results.isEmpty
                    ? const Center(child: Text('Entrez au moins 3 lettres pour chercher.', style: TextStyle(color: EeccColors.textSecondary)))
                    : ListView.builder(
                        itemCount: _results.length,
                        itemBuilder: (context, index) {
                          final item = _results[index];
                          return ListTile(
                            title: Text(item['reference'] as String, style: EeccType.scripture(size: 15, weight: FontWeight.w700, color: EeccColors.goldLiturgical, height: 1.3)),
                            subtitle: Text(item['text'] as String, maxLines: 2, overflow: TextOverflow.ellipsis, style: EeccType.scripture(size: 14, height: 1.45)),
                            onTap: () {
                              Navigator.pop(context);
                              widget.onSelectResult(item['bookKey'] as String, item['chapter'] as int);
                            },
                          );
                        },
                      ),
              ),
          ],
        ),
      ),
    );
  }
}
