using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using EeccStudio.Core.Graphics;
using EeccStudio.Core.Models;

namespace EeccStudio;

public enum PresetPickerKind
{
    Style,
    Motion,
    ExitMotion,
    Shape,
}

/// <summary>
/// Grille de vignettes pour choisir un style, une animation (entrée ou sortie) ou une forme.
/// Chaque vignette est dessinée par le vrai moteur d'habillage, avec le texte de l'élément en cours.
/// </summary>
public partial class PresetPickerWindow : Window
{
    private const string ProCategory = "★ Sélection Pro";
    private const string AllCategory = "Tout le catalogue";
    private const int PageSize = 120;
    private const double TileWidth = 236;
    private const double TileHeight = 132;

    private sealed record PickItem(string Id, string Name, string Category, bool IsPro, string Search);

    private readonly PresetPickerKind _kind;
    private readonly StudioSource _sample;
    private readonly List<PickItem> _all;
    private readonly Dictionary<string, Border> _tiles = new();
    private List<PickItem> _filtered = [];
    private int _shown;
    private OverlayPlayback? _hoverPlayback;
    private bool _ready;

    /// <summary>Identifiant choisi ; chaîne vide = sortie miroir (pour une sortie).</summary>
    public string SelectedId { get; private set; }

    public PresetPickerWindow(PresetPickerKind kind, string? currentId, StudioSource sample)
    {
        InitializeComponent();
        _kind = kind;
        SelectedId = currentId ?? "";
        _sample = sample.Clone(newId: false);
        _sample.IsVisible = true;
        _sample.DynamicKind = sample.DynamicKind;
        if (string.IsNullOrWhiteSpace(_sample.TextContent))
            _sample.TextContent = "Église EECC";
        if (_sample.Type == SourceType.ScrollingTicker)
            _sample.Type = SourceType.Text;
        if (_sample.Type == SourceType.Image && kind == PresetPickerKind.Style)
            _sample.Type = SourceType.Text;
        _sample.XPercent = 5;
        _sample.YPercent = 22;
        _sample.WidthPercent = 90;
        _sample.HeightPercent = 56;
        _sample.FontSize = 15;
        _sample.GraphicPlaced = true;

        (LblTitle.Text, _all) = kind switch
        {
            PresetPickerKind.Style => ("Choisir un style", GraphicPresetCatalog.Styles
                .Select(s => new PickItem(s.Id, s.Name, s.IsPro ? ProCategory : s.Category, s.IsPro,
                    $"{s.Name} {s.Category} {s.FamilyLabel} {s.PaletteName} {s.FontFamily}"))
                .ToList()),
            PresetPickerKind.Shape => ("Choisir une forme", GraphicPresetCatalog.Shapes
                .Select(s => new PickItem(s.Id, s.Name, s.IsPro ? ProCategory : s.Category, s.IsPro,
                    $"{s.Name} {s.Category} {s.GeometryKind}"))
                .ToList()),
            _ => (kind == PresetPickerKind.ExitMotion ? "Choisir l'animation de sortie" : "Choisir l'animation d'entrée",
                GraphicPresetCatalog.Motions
                    .Select(m => new PickItem(m.Id, m.Name, m.IsPro ? ProCategory : m.Category, m.IsPro,
                        $"{m.Name} {m.Category} {OverlayMotion.Label(m.Kind)} {OverlayEase.Label(m.EasingKind)}"))
                    .ToList()),
        };

        if (kind is PresetPickerKind.Motion or PresetPickerKind.ExitMotion)
            LblHint.Text = "Survolez une vignette pour voir l'animation. Cliquez pour choisir, double-cliquez pour valider.";
        if (kind == PresetPickerKind.ExitMotion)
        {
            BtnMirror.Visibility = Visibility.Visible;
            LblHint.Text += " La sortie se joue à l'envers : l'habillage repart par où il est arrivé.";
        }

        var categories = new List<string> { ProCategory, AllCategory };
        categories.AddRange(_all.Where(i => !i.IsPro).Select(i => i.Category).Distinct().OrderBy(c => c));
        ComboCategory.ItemsSource = categories;

        // Ouvre sur la catégorie de l'élément actuel s'il vient du grand catalogue.
        var current = _all.FirstOrDefault(i => string.Equals(i.Id, SelectedId, StringComparison.OrdinalIgnoreCase));
        ComboCategory.SelectedItem = current == null || current.IsPro ? ProCategory : current.Category;

        Loaded += (_, _) =>
        {
            _ready = true;
            ApplyFilter();
        };
        Closed += (_, _) => _hoverPlayback?.Stop();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready)
            ApplyFilter();
    }

    private void ApplyFilter()
    {
        var category = ComboCategory.SelectedItem as string ?? ProCategory;
        var words = (TxtSearch.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<PickItem> query = _all;
        if (words.Length == 0)
        {
            query = category switch
            {
                ProCategory => query.Where(i => i.IsPro),
                AllCategory => query,
                _ => query.Where(i => i.Category == category),
            };
        }
        // Une recherche couvre tout le catalogue, la Sélection Pro en premier.
        foreach (var word in words)
            query = query.Where(i => i.Search.Contains(word, StringComparison.CurrentCultureIgnoreCase));
        _filtered = query.OrderByDescending(i => i.IsPro).ToList();

        _hoverPlayback?.Stop();
        _hoverPlayback = null;
        TilePanel.Children.Clear();
        _tiles.Clear();
        _shown = 0;
        ShowMore();
        Scroller.ScrollToTop();
    }

    private void More_Click(object sender, RoutedEventArgs e) => ShowMore();

    private void ShowMore()
    {
        foreach (var item in _filtered.Skip(_shown).Take(PageSize))
        {
            var tile = BuildTile(item);
            _tiles[item.Id] = tile;
            TilePanel.Children.Add(tile);
        }
        _shown = Math.Min(_filtered.Count, _shown + PageSize);
        BtnMore.Visibility = _shown < _filtered.Count ? Visibility.Visible : Visibility.Collapsed;
        LblCount.Text = _filtered.Count == 0
            ? "Aucun résultat"
            : $"{_shown} affichés sur {_filtered.Count} · catalogue complet : {_all.Count}";
        HighlightSelection();
    }

    private StudioSource SampleFor(PickItem item)
    {
        var source = _sample.Clone(newId: false);
        switch (_kind)
        {
            case PresetPickerKind.Style:
                source.StylePresetId = item.Id;
                break;
            case PresetPickerKind.Shape:
                source.ShapePresetId = item.Id;
                break;
            default:
                source.MotionPresetId = item.Id;
                break;
        }
        return source;
    }

    private Border BuildTile(PickItem item)
    {
        var preview = new Canvas
        {
            Width = TileWidth - 12,
            Height = TileHeight - 40,
            ClipToBounds = true,
            Background = new LinearGradientBrush(Color.FromRgb(0x24, 0x2B, 0x36), Color.FromRgb(0x10, 0x14, 0x1A), 90),
        };
        DrawStatic(preview, item);

        var label = new TextBlock
        {
            Text = item.Name,
            Foreground = Brushes.White,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 6, 2, 0),
            ToolTip = item.Name,
        };
        var stack = new StackPanel();
        stack.Children.Add(preview);
        stack.Children.Add(label);

        var tile = new Border
        {
            Width = TileWidth,
            Height = TileHeight,
            Margin = new Thickness(6),
            Padding = new Thickness(6),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromRgb(0x16, 0x1B, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x30, 0x36, 0x3D)),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = stack,
            Tag = item,
        };
        tile.MouseLeftButtonDown += (_, e) =>
        {
            SelectedId = item.Id;
            HighlightSelection();
            if (e.ClickCount >= 2)
            {
                DialogResult = true;
            }
        };
        if (_kind is PresetPickerKind.Motion or PresetPickerKind.ExitMotion)
        {
            tile.MouseEnter += (_, _) => PlayHover(preview, item);
            tile.MouseLeave += (_, _) =>
            {
                _hoverPlayback?.Stop();
                _hoverPlayback = null;
                DrawStatic(preview, item);
            };
        }
        return tile;
    }

    private void DrawStatic(Canvas preview, PickItem item)
    {
        preview.Children.Clear();
        var element = OverlayPlayback.BuildStatic(SampleFor(item), preview.Width, preview.Height, 0.72);
        preview.Children.Add(element);
        if (_kind is PresetPickerKind.Motion or PresetPickerKind.ExitMotion)
        {
            var motion = GraphicPresetCatalog.FindMotion(item.Id, GraphicMotion.Fade);
            var badge = new TextBlock
            {
                Text = $"{motion.DurationMs} ms · {OverlayEase.Label(motion.EasingKind)}",
                Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)),
                FontSize = 9.5,
            };
            Canvas.SetLeft(badge, 4);
            Canvas.SetTop(badge, 2);
            preview.Children.Add(badge);
        }
    }

    private void PlayHover(Canvas preview, PickItem item)
    {
        _hoverPlayback?.Stop();
        var playback = new OverlayPlayback { FontScale = 0.72 };
        var source = SampleFor(item);
        if (_kind == PresetPickerKind.ExitMotion)
        {
            // Démonstration de la sortie : l'habillage s'affiche puis repart.
            source.ExitMotionPresetId = item.Id;
            source.MotionPresetId = "pro_cut";
            preview.Children.Clear();
            playback.Paint(preview, [source]);
            var hidden = source.Clone(newId: false);
            hidden.IsVisible = false;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (ReferenceEquals(_hoverPlayback, playback))
                    playback.Paint(preview, [hidden]);
            };
            timer.Start();
        }
        else
        {
            preview.Children.Clear();
            playback.Paint(preview, [source]);
        }
        _hoverPlayback = playback;
    }

    private void HighlightSelection()
    {
        var normal = new SolidColorBrush(Color.FromRgb(0x30, 0x36, 0x3D));
        var selected = new SolidColorBrush(Color.FromRgb(0x20, 0x89, 0xE6));
        foreach (var (id, tile) in _tiles)
        {
            var isSelected = string.Equals(id, SelectedId, StringComparison.OrdinalIgnoreCase);
            tile.BorderBrush = isSelected ? selected : normal;
            tile.BorderThickness = new Thickness(isSelected ? 2 : 1);
        }
    }

    private void Mirror_Click(object sender, RoutedEventArgs e)
    {
        SelectedId = "";
        DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
