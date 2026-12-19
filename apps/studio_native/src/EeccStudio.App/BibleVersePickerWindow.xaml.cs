using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EeccStudio.Core.Bible;
using EeccStudio.Core.Models;

namespace EeccStudio;

/// <summary>Recherche un verset (référence ou mots) et l'affiche à l'écran en un clic.</summary>
public partial class BibleVersePickerWindow : Window
{
    public const string DefaultStyleId = "pro_verse_or_sacre";
    public const string DefaultMotionId = "pro_verse";
    private const string SourceName = "Verset biblique";

    private static Task<BibleLibrary>? _loading;

    private readonly StudioScene _scene;
    private readonly OverlayPlayback _preview = new();
    private BibleLibrary? _bible;
    private bool _syncing;
    private string _styleId = DefaultStyleId;
    private string _motionId = DefaultMotionId;

    public event Action? Applied;

    public BibleVersePickerWindow(StudioScene scene)
    {
        InitializeComponent();
        _scene = scene;

        // Reprend le style du dernier verset affiché, pour garder une présentation constante.
        var previous = scene.Sources.LastOrDefault(s => s.Type == SourceType.BibleVerse && !string.IsNullOrWhiteSpace(s.StylePresetId));
        if (previous != null)
        {
            _styleId = previous.StylePresetId;
            if (!string.IsNullOrWhiteSpace(previous.MotionPresetId))
                _motionId = previous.MotionPresetId;
        }
        UpdateButtons();

        Loaded += async (_, _) =>
        {
            PreviewCanvas.SizeChanged += (_, _) => ShowPreview();
            LblStatus.Text = "Chargement de la Bible…";
            try
            {
                _bible = await LoadAsync();
                ComboBook.ItemsSource = _bible.Books;
                var john = _bible.FindBook("Jean");
                _syncing = true;
                ComboBook.SelectedItem = john ?? _bible.Books.FirstOrDefault();
                _syncing = false;
                SelectPassage(_bible.ParseReference("Jean 3:16"));
                LblStatus.Text = $"{_bible.Books.Count} livres chargés.";
                TxtQuery.Focus();
            }
            catch (Exception ex)
            {
                LblStatus.Text = "Bible introuvable : " + ex.Message;
                BtnShow.IsEnabled = false;
            }
        };
        Closed += (_, _) => _preview.Stop();
    }

    private static Task<BibleLibrary> LoadAsync()
    {
        return _loading ??= Task.Run(() =>
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Bible", "LSG.json");
            if (!File.Exists(path))
                throw new FileNotFoundException("Fichier LSG.json manquant", path);
            return BibleLibrary.Load(path);
        });
    }

    // ------------------------------------------------------------------

    private void TxtQuery_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            RunSearch();
            e.Handled = true;
        }
    }

    private void Search_Click(object sender, RoutedEventArgs e) => RunSearch();

    private void RunSearch()
    {
        if (_bible == null)
            return;
        var query = TxtQuery.Text.Trim();
        if (query.Length == 0)
            return;

        // Une référence valide (« Jean 3:16 ») est prioritaire sur la recherche par mots.
        var looksLikeReference = query.Any(char.IsDigit);
        var passage = looksLikeReference ? _bible.ParseReference(query) : null;
        if (passage != null)
        {
            SelectPassage(passage);
            ListResults.ItemsSource = null;
            LblResults.Text = "Résultats";
            return;
        }

        var hits = _bible.Search(query, 200);
        ListResults.ItemsSource = hits;
        LblResults.Text = hits.Count >= 200 ? "Résultats (200 premiers — précisez la recherche)" : $"Résultats ({hits.Count})";
        if (hits.Count == 0)
        {
            // Dernière chance : un nom de livre seul (« Psaumes »).
            var book = _bible.ParseReference(query);
            if (book != null)
                SelectPassage(book with { ToVerse = book.FromVerse });
        }
    }

    private void ListResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListResults.SelectedItem is BibleVerseHit hit)
            SelectPassage(new BiblePassage(hit.Book, hit.Chapter, hit.Verse, hit.Verse));
    }

    private void SelectPassage(BiblePassage? passage)
    {
        if (passage == null)
            return;
        _syncing = true;
        ComboBook.SelectedItem = passage.Book;
        FillChapters(passage.Book);
        ComboChapter.SelectedItem = passage.Chapter;
        FillVerses(passage.Book, passage.Chapter);
        ComboFrom.SelectedItem = passage.FromVerse;
        ComboTo.SelectedItem = passage.ToVerse;
        _syncing = false;
        UpdateText();
    }

    private void FillChapters(BibleBook book) =>
        ComboChapter.ItemsSource = Enumerable.Range(1, book.Chapters.Count).ToList();

    private void FillVerses(BibleBook book, int chapter)
    {
        var count = chapter >= 1 && chapter <= book.Chapters.Count ? book.Chapters[chapter - 1].Length : 0;
        var verses = Enumerable.Range(1, Math.Max(0, count)).ToList();
        ComboFrom.ItemsSource = verses;
        ComboTo.ItemsSource = verses;
    }

    private void ComboBook_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || ComboBook.SelectedItem is not BibleBook book)
            return;
        SelectPassage(new BiblePassage(book, 1, 1, 1));
    }

    private void ComboChapter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || ComboBook.SelectedItem is not BibleBook book || ComboChapter.SelectedItem is not int chapter)
            return;
        SelectPassage(new BiblePassage(book, chapter, 1, 1));
    }

    private void ComboVerse_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
            return;
        if (ComboFrom.SelectedItem is int from && ComboTo.SelectedItem is int to && to < from)
        {
            _syncing = true;
            // Garder une plage valide : le « au verset » suit le « du verset ».
            if (ReferenceEquals(sender, ComboFrom)) ComboTo.SelectedItem = from; else ComboFrom.SelectedItem = to;
            _syncing = false;
        }
        UpdateText();
    }

    private void Numbers_Changed(object sender, RoutedEventArgs e) => UpdateText();

    private BiblePassage? CurrentPassage()
    {
        if (ComboBook.SelectedItem is not BibleBook book || ComboChapter.SelectedItem is not int chapter
            || ComboFrom.SelectedItem is not int from || ComboTo.SelectedItem is not int to)
            return null;
        return new BiblePassage(book, chapter, from, Math.Max(from, to));
    }

    private void UpdateText()
    {
        var passage = CurrentPassage();
        if (passage == null)
            return;
        _syncing = true;
        TxtVerse.Text = "« " + passage.Text(ChkNumbers.IsChecked == true) + " »";
        TxtReference.Text = $"{passage.Reference} ({BibleLibrary.VersionLabel})";
        _syncing = false;
        _preview.ResetAnimations();
        ShowPreview();
    }

    private void Preview_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_syncing)
            ShowPreview();
    }

    // ------------------------------------------------------------------

    private void Style_Click(object sender, RoutedEventArgs e)
    {
        var picker = new PresetPickerWindow(PresetPickerKind.Style, _styleId, BuildSource()) { Owner = this };
        if (picker.ShowDialog() == true && picker.SelectedId.Length > 0)
        {
            _styleId = picker.SelectedId;
            UpdateButtons();
            ShowPreview();
        }
    }

    private void Motion_Click(object sender, RoutedEventArgs e)
    {
        var picker = new PresetPickerWindow(PresetPickerKind.Motion, _motionId, BuildSource()) { Owner = this };
        if (picker.ShowDialog() == true && picker.SelectedId.Length > 0)
        {
            _motionId = picker.SelectedId;
            UpdateButtons();
            _preview.ResetAnimations();
            ShowPreview();
        }
    }

    private void UpdateButtons()
    {
        BtnStyle.Content = "Style : " + GraphicPresetCatalog.FindStyle(_styleId, GraphicTextStyle.Verse).Name;
        BtnMotion.Content = "Entrée : " + GraphicPresetCatalog.FindMotion(_motionId, GraphicMotion.Fade).Name;
    }

    private static double FontSizeFor(string text) => text.Length switch
    {
        <= 110 => 22,
        <= 220 => 19,
        <= 380 => 16,
        _ => 13,
    };

    private StudioSource BuildSource()
    {
        var text = TxtVerse.Text.Trim();
        var style = GraphicPresetCatalog.FindStyle(_styleId, GraphicTextStyle.Verse);
        return new StudioSource
        {
            Id = "bible-preview",
            Name = SourceName,
            Type = SourceType.BibleVerse,
            TextContent = text,
            SecondaryText = TxtReference.Text.Trim(),
            StylePresetId = style.Id,
            TextStyle = style.BaseStyle,
            MotionPresetId = _motionId,
            ShapePresetId = "pro_rounded",
            Shape = GraphicShape.Rounded,
            XPercent = 8,
            YPercent = 60,
            WidthPercent = 84,
            HeightPercent = 30,
            FontSize = FontSizeFor(text),
            GraphicPlaced = true,
            IsVisible = true,
        };
    }

    private void ShowPreview()
    {
        if (!IsLoaded || string.IsNullOrWhiteSpace(TxtVerse.Text))
            return;
        _preview.Paint(PreviewCanvas, [BuildSource()]);
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtVerse.Text))
            return;
        var built = BuildSource();

        // Le verset réutilise toujours le même habillage de la scène : un seul verset à l'écran.
        var target = _scene.Sources.FirstOrDefault(s => s.Type == SourceType.BibleVerse && s.Name == SourceName);
        if (target == null)
        {
            target = built.Clone(newId: true);
            _scene.Sources.Add(target);
        }
        else
        {
            target.TextContent = built.TextContent;
            target.SecondaryText = built.SecondaryText;
            target.StylePresetId = built.StylePresetId;
            target.TextStyle = built.TextStyle;
            target.MotionPresetId = built.MotionPresetId;
            target.FontSize = built.FontSize;
            target.GraphicPlaced = true;
            if (string.IsNullOrWhiteSpace(target.ShapePresetId))
                target.ShapePresetId = built.ShapePresetId;
        }
        target.IsVisible = true;
        Applied?.Invoke();
        LblStatus.Text = $"{built.SecondaryText} envoyé vers le Preview. Utilisez Transition pour le passer au Direct.";
    }
}
