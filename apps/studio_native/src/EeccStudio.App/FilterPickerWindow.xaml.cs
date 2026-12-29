using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using EeccStudio.Core.Graphics;

namespace EeccStudio;

/// <summary>
/// Choix du filtre de la sortie programme : vignettes tirées de l'image à l'antenne,
/// grand aperçu en direct et dosage. Rien ne change à l'antenne avant « Appliquer ».
/// </summary>
public partial class FilterPickerWindow : Window
{
    private const string ProCategory = "★ Sélection Pro";
    private const string AllCategory = "Tout le catalogue";
    private const int PageSize = 96;
    private const int ThumbWidth = 160;
    private const int ThumbHeight = 90;

    private static readonly Brush TileBorder = Frozen(0x30, 0x36, 0x3D);
    private static readonly Brush SelectedBorder = Frozen(0x20, 0x89, 0xE6);
    private static readonly Brush OnAirBorder = Frozen(0x2F, 0xE0, 0x6A);

    private readonly Func<BitmapSource?> _program;
    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dictionary<string, Border> _tiles = new();
    private byte[] _thumb = [];
    private BitmapSource _still;
    private List<ProgramFilter> _filtered = [];
    private ProgramFilter? _selected;
    private ProgramFilterKernel? _selectedKernel;
    private int _shown;
    private bool _ready;

    public FilterPickerWindow(Func<BitmapSource?> program)
    {
        InitializeComponent();
        _program = program;
        _selected = ProgramFilterState.Current;

        var picture = program();
        _still = picture ?? TestPicture();
        LblSample.Text = picture == null
            ? "Aucune caméra à l'antenne : les aperçus utilisent une image d'essai."
            : "Aperçus calculés sur l'image à l'antenne.";
        PrepareThumbnail(_still);

        SldIntensity.Value = _selected == null ? 100 : Math.Round(ProgramFilterState.Intensity * 100);
        ComboCategory.ItemsSource = new[] { ProCategory, AllCategory }.Concat(ProgramFilterCatalog.Categories).ToList();
        ComboCategory.SelectedItem = _selected == null || _selected.IsPro ? ProCategory : _selected.Category;

        _live.Tick += (_, _) => ShowPreview();
        ProgramFilterState.Changed += OnProgramChanged;
        Loaded += (_, _) =>
        {
            _ready = true;
            ApplySearch();
            Select(_selected);
            ShowOnAir();
            _live.Start();
        };
        Closed += (_, _) =>
        {
            _live.Stop();
            ProgramFilterState.Changed -= OnProgramChanged;
        };
    }

    private void Filter_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready)
            ApplySearch();
    }

    private void ApplySearch()
    {
        var category = ComboCategory.SelectedItem as string ?? ProCategory;
        var words = (TxtSearch.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<ProgramFilter> query = ProgramFilterCatalog.All;
        // Une recherche couvre tout le catalogue ; sinon on suit la catégorie.
        if (words.Length == 0 && category == ProCategory)
            query = query.Where(f => f.IsPro);
        else if (words.Length == 0 && category != AllCategory)
            query = query.Where(f => f.Category == category);
        foreach (var word in words)
            query = query.Where(f => $"{f.Name} {f.Category}".Contains(word, StringComparison.CurrentCultureIgnoreCase));
        _filtered = query.ToList();

        TilePanel.Children.Clear();
        _tiles.Clear();
        _shown = 0;
        ShowMore();
        Scroller.ScrollToTop();
    }

    private void More_Click(object sender, RoutedEventArgs e) => ShowMore();

    private void ShowMore()
    {
        foreach (var filter in _filtered.Skip(_shown).Take(PageSize))
        {
            var tile = BuildTile(filter);
            _tiles[filter.Id] = tile;
            TilePanel.Children.Add(tile);
        }
        _shown = Math.Min(_filtered.Count, _shown + PageSize);
        BtnMore.Visibility = _shown < _filtered.Count ? Visibility.Visible : Visibility.Collapsed;
        LblCount.Text = _filtered.Count == 0
            ? "Aucun résultat"
            : $"{_shown} affichés sur {_filtered.Count} · {ProgramFilterCatalog.All.Count} filtres au total";
        Highlight();
    }

    private Border BuildTile(ProgramFilter filter)
    {
        var pixels = (byte[])_thumb.Clone();
        new ProgramFilterKernel(filter.Look).Apply(pixels, ThumbWidth, ThumbHeight, ThumbWidth * 4, 4);
        var image = BitmapSource.Create(ThumbWidth, ThumbHeight, 96, 96, PixelFormats.Bgra32, null, pixels, ThumbWidth * 4);
        image.Freeze();

        var stack = new StackPanel { Width = ThumbWidth };
        stack.Children.Add(new Image { Source = image, Width = ThumbWidth, Height = ThumbHeight });
        stack.Children.Add(new TextBlock
        {
            Text = filter.Name,
            Foreground = Brushes.White,
            FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 4, 2, 0),
        });
        var tile = new Border
        {
            Child = stack,
            Padding = new Thickness(4),
            Margin = new Thickness(4),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(2),
            BorderBrush = TileBorder,
            Cursor = Cursors.Hand,
            ToolTip = $"{filter.Name} — {filter.Category}",
        };
        tile.MouseLeftButtonDown += (_, e) =>
        {
            Select(filter);
            if (e.ClickCount == 2)
                Apply();
        };
        return tile;
    }

    private void Select(ProgramFilter? filter)
    {
        _selected = filter;
        LblSelected.Text = filter?.Name ?? "Sans filtre";
        RebuildKernel();
        Highlight();
    }

    private void Intensity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LblIntensity == null)
            return;
        LblIntensity.Text = $"{e.NewValue:0} %";
        RebuildKernel();
    }

    private void RebuildKernel()
    {
        _selectedKernel = _selected == null
            ? null
            : new ProgramFilterKernel(_selected.Look.Blend(SldIntensity.Value / 100));
        if (_ready)
            ShowPreview();
    }

    private void ShowPreview()
    {
        var picture = _program() ?? _still;
        ImgOriginal.Source = picture;
        ImgFiltered.Source = ProgramFilterState.Render(picture, _selectedKernel, 800);
    }

    private void Highlight()
    {
        foreach (var (id, tile) in _tiles)
        {
            tile.BorderBrush = string.Equals(id, _selected?.Id, StringComparison.OrdinalIgnoreCase) ? SelectedBorder
                : string.Equals(id, ProgramFilterState.Current?.Id, StringComparison.OrdinalIgnoreCase) ? OnAirBorder
                : TileBorder;
        }
    }

    private void Apply() => ProgramFilterState.Set(_selected?.Id, SldIntensity.Value / 100);

    private void Apply_Click(object sender, RoutedEventArgs e) => Apply();

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        ProgramFilterState.Set(null, 1);
        SldIntensity.Value = 100;
        Select(null);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnProgramChanged()
    {
        ShowOnAir();
        Highlight();
    }

    private void ShowOnAir() => LblOnAir.Text = "À l'antenne — " + ProgramFilterState.Label;

    /// <summary>Recadre au format 16:9 et réduit l'image aux dimensions d'une vignette.</summary>
    private void PrepareThumbnail(BitmapSource picture)
    {
        var width = picture.PixelWidth;
        var height = picture.PixelHeight;
        var cropWidth = Math.Min(width, Math.Max(1, height * 16 / 9));
        var cropHeight = Math.Min(height, Math.Max(1, width * 9 / 16));
        BitmapSource image = new CroppedBitmap(picture,
            new Int32Rect((width - cropWidth) / 2, (height - cropHeight) / 2, cropWidth, cropHeight));
        image = new TransformedBitmap(image,
            new ScaleTransform(ThumbWidth / (double)cropWidth, ThumbHeight / (double)cropHeight));
        image = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);

        // Les arrondis de mise à l'échelle peuvent donner un pixel de plus ou de moins.
        var source = new byte[image.PixelWidth * 4 * image.PixelHeight];
        image.CopyPixels(source, image.PixelWidth * 4, 0);
        _thumb = new byte[ThumbWidth * 4 * ThumbHeight];
        for (var y = 0; y < ThumbHeight; y++)
        {
            var from = Math.Min(y, image.PixelHeight - 1) * image.PixelWidth * 4;
            var count = Math.Min(ThumbWidth, image.PixelWidth) * 4;
            Array.Copy(source, from, _thumb, y * ThumbWidth * 4, count);
        }
    }

    /// <summary>Image d'essai : ciel, estrade, tons de peau et couleurs vives.</summary>
    private static BitmapSource TestPicture()
    {
        const int width = 640, height = 360;
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x2B, 0x5C, 0x9A), Color.FromRgb(0xF0, 0xD9, 0xB5), 90),
                null, new Rect(0, 0, width, 230));
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(0x7A, 0x4A, 0x2A), Color.FromRgb(0x1E, 0x12, 0x0C), 90),
                null, new Rect(0, 230, width, height - 230));
            dc.DrawEllipse(new RadialGradientBrush(Color.FromArgb(0xE0, 0xFF, 0xF4, 0xD0), Color.FromArgb(0, 0xFF, 0xF4, 0xD0)),
                null, new Point(500, 70), 90, 90);
            string[] skins = ["#F1C9A5", "#C68B62", "#8D5A3B", "#4E3024"];
            for (var i = 0; i < skins.Length; i++)
            {
                var x = 90 + i * 100;
                var skin = new SolidColorBrush((Color)ColorConverter.ConvertFromString(skins[i]));
                var cloth = new SolidColorBrush(i % 2 == 0 ? Color.FromRgb(0xF2, 0xF2, 0xF2) : Color.FromRgb(0x14, 0x18, 0x24));
                dc.DrawRoundedRectangle(cloth, null, new Rect(x - 36, 185, 72, 120), 26, 26);
                dc.DrawEllipse(skin, null, new Point(x, 155), 30, 36);
            }
            string[] patches = ["#D32F2F", "#F9A825", "#2E7D32", "#1565C0", "#8E24AA", "#FFFFFF", "#808080", "#000000"];
            for (var i = 0; i < patches.Length; i++)
                dc.DrawRectangle(new SolidColorBrush((Color)ColorConverter.ConvertFromString(patches[i])), null,
                    new Rect(i * width / 8.0, 320, width / 8.0, 40));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
