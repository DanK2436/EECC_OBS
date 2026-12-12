using System.IO;
using System.Windows;
using System.Windows.Controls;
using EeccStudio.Core.Models;
using Microsoft.Win32;

namespace EeccStudio;

public partial class GraphicsBoardWindow : Window
{
    private readonly StudioScene _scene;
    private readonly OverlayPlayback _preview = new();
    private StudioSource? _current;
    private bool _loading;

    public event Action? Applied;

    public GraphicsBoardWindow(StudioScene scene, StudioSource? focus = null)
    {
        InitializeComponent();
        _scene = scene;

        ComboStyle.ItemsSource = GraphicPresetCatalog.Styles;
        ComboStyle.DisplayMemberPath = nameof(GraphicStylePreset.Name);
        LblStyleCount.Text = $"Style ({GraphicPresetCatalog.Styles.Count})";

        ComboMotion.ItemsSource = GraphicPresetCatalog.Motions;
        ComboMotion.DisplayMemberPath = nameof(GraphicMotionPreset.Name);
        LblMotionCount.Text = $"Animation ({GraphicPresetCatalog.Motions.Count})";

        ComboShape.ItemsSource = GraphicPresetCatalog.Shapes;
        ComboShape.DisplayMemberPath = nameof(GraphicShapePreset.Name);
        LblShapeCount.Text = $"Forme ({GraphicPresetCatalog.Shapes.Count})";

        ComboTickerTemplate.ItemsSource = GraphicPresetCatalog.TickerTemplates;
        ComboTickerTemplate.DisplayMemberPath = nameof(TickerTemplatePreset.Name);

        Loaded += (_, _) =>
        {
            PreviewCanvas.SizeChanged += (_, _) => ShowPreview();
            RefreshList(focus);
        };
        ComboStyle.SelectionChanged += (_, _) => ShowPreview();
        ComboMotion.SelectionChanged += (_, _) => ShowPreview();
        ComboShape.SelectionChanged += (_, _) => ShowPreview();
        TxtName.TextChanged += (_, _) => ShowPreview();
        TxtPrimary.TextChanged += (_, _) => ShowPreview();
        TxtSecondary.TextChanged += (_, _) => ShowPreview();
    }

    private void RefreshList(StudioSource? focus)
    {
        var items = _scene.Sources.Where(GraphicPlacement.IsGraphic).ToList();
        ListGraphics.ItemsSource = items;
        ListGraphics.DisplayMemberPath = nameof(StudioSource.Name);
        if (focus != null && items.Contains(focus))
            ListGraphics.SelectedItem = focus;
        else if (items.Count > 0)
            ListGraphics.SelectedIndex = 0;
    }

    private void ListGraphics_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListGraphics.SelectedItem is not StudioSource source)
        {
            _current = null;
            return;
        }

        _loading = true;
        _current = source;
        GraphicPlacement.Ensure(source);
        TxtName.Text = source.Name;
        TxtPrimary.Text = source.TextContent;
        TxtSecondary.Text = source.SecondaryText;

        ComboStyle.SelectedItem = GraphicPresetCatalog.FindStyle(source.StylePresetId, source.TextStyle);
        ComboMotion.SelectedItem = GraphicPresetCatalog.FindMotion(source.MotionPresetId, source.Motion);
        ComboShape.SelectedItem = GraphicPresetCatalog.FindShape(source.ShapePresetId, source.Shape);

        SliderX.Value = source.XPercent;
        SliderY.Value = source.YPercent;
        SliderW.Value = Math.Clamp(source.WidthPercent, SliderW.Minimum, SliderW.Maximum);
        SliderH.Value = Math.Clamp(source.HeightPercent, SliderH.Minimum, SliderH.Maximum);
        SliderSize.Value = source.FontSize > 0 ? source.FontSize : 16;
        SliderSpeed.Value = source.ScrollSpeed;

        var image = source.Type == SourceType.Image;
        var isTicker = source.Type == SourceType.ScrollingTicker || source.Motion == GraphicMotion.Scroll;
        PanelTickerTemplate.Visibility = isTicker ? Visibility.Visible : Visibility.Collapsed;
        if (isTicker && !string.IsNullOrWhiteSpace(source.TickerTemplateId))
        {
            ComboTickerTemplate.SelectedItem = GraphicPresetCatalog.TickerTemplates
                .FirstOrDefault(t => t.Id == source.TickerTemplateId);
        }

        LblPrimary.Text = image ? "Légende" : "Texte";
        LblSecondary.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
        TxtSecondary.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
        BtnBrowse.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;
        ShowPreview();
    }

    private void ComboTickerTemplate_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _current == null) return;
        if (ComboTickerTemplate.SelectedItem is not TickerTemplatePreset tpl) return;

        _loading = true;
        _current.TickerTemplateId = tpl.Id;
        if (string.IsNullOrWhiteSpace(TxtPrimary.Text) || GraphicPresetCatalog.TickerTemplates.Any(t => t.SampleText == TxtPrimary.Text))
            TxtPrimary.Text = tpl.SampleText;
        ComboStyle.SelectedItem = GraphicPresetCatalog.FindStyle(tpl.StylePresetId, GraphicTextStyle.InfoRibbon);
        ComboMotion.SelectedItem = GraphicPresetCatalog.FindMotion(tpl.MotionPresetId, GraphicMotion.Scroll);
        ComboShape.SelectedItem = GraphicPresetCatalog.FindShape(tpl.ShapePresetId, GraphicShape.Rectangle);
        SliderSpeed.Value = tpl.DefaultSpeed;
        _loading = false;
        ShowPreview();
    }

    private void AddStill_Click(object sender, RoutedEventArgs e) => Add(new StudioSource
    {
        Name = "Texte",
        Type = SourceType.Text,
        TextContent = "Nouveau titre",
        SecondaryText = "",
        TextStyle = GraphicTextStyle.LowerThird,
        Motion = GraphicMotion.Slide,
        Shape = GraphicShape.AccentCard,
        IsVisible = true,
    });

    private void AddScroll_Click(object sender, RoutedEventArgs e)
    {
        var tpl = GraphicPresetCatalog.TickerTemplates[0];
        Add(new StudioSource
        {
            Name = "Texte défilant",
            Type = SourceType.ScrollingTicker,
            TextContent = tpl.SampleText,
            Motion = GraphicMotion.Scroll,
            StylePresetId = tpl.StylePresetId,
            MotionPresetId = tpl.MotionPresetId,
            ShapePresetId = tpl.ShapePresetId,
            TickerTemplateId = tpl.Id,
            ScrollSpeed = tpl.DefaultSpeed,
            IsVisible = true,
        });
    }

    private void AddImage_Click(object sender, RoutedEventArgs e)
    {
        var source = new StudioSource
        {
            Name = "Image",
            Type = SourceType.Image,
            Shape = GraphicShape.Rounded,
            Motion = GraphicMotion.Fade,
            IsVisible = true,
        };
        if (PickImage(source))
            Add(source);
    }

    private void Add(StudioSource source)
    {
        GraphicPlacement.Ensure(source);
        _scene.Sources.Add(source);
        RefreshList(source);
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
            return;
        if (PickImage(_current))
            ShowPreview();
    }

    private static bool PickImage(StudioSource source)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp",
            Title = "Choisir une image",
        };
        if (dialog.ShowDialog() != true)
            return false;
        source.ImagePath = dialog.FileName;
        source.Name = Path.GetFileNameWithoutExtension(dialog.FileName);
        return true;
    }

    private void Slider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded)
            return;
        LblX.Text = $"X  {SliderX.Value:0}";
        LblY.Text = $"Y  {SliderY.Value:0}";
        LblW.Text = $"Largeur  {SliderW.Value:0}";
        LblH.Text = $"Hauteur  {SliderH.Value:0}";
        LblSize.Text = $"Taille du texte  {SliderSize.Value:0}";
        LblSpeed.Text = $"Vitesse  {SliderSpeed.Value:0}";
        ShowPreview();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        _current.IsVisible = true;
        _current.GraphicPlaced = true;
        WriteCurrent();
        Applied?.Invoke();
        ShowPreview();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
            return;
        // Masquer de l'écran sans supprimer de la scène pour permettre un ré-affichage ultérieur
        _current.IsVisible = false;
        Applied?.Invoke();
        ShowPreview();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
            return;
        _scene.Sources.Remove(_current);
        _current = null;
        RefreshList(null);
        Applied?.Invoke();
    }

    private void WriteCurrent()
    {
        if (_current == null)
            return;
        _current.Name = string.IsNullOrWhiteSpace(TxtName.Text) ? _current.Name : TxtName.Text.Trim();
        _current.TextContent = TxtPrimary.Text;
        _current.SecondaryText = TxtSecondary.Text;

        if (ComboStyle.SelectedItem is GraphicStylePreset st)
        {
            _current.StylePresetId = st.Id;
            _current.TextStyle = st.BaseStyle;
        }
        if (ComboMotion.SelectedItem is GraphicMotionPreset mo)
        {
            _current.MotionPresetId = mo.Id;
            _current.Motion = mo.BaseMotion;
        }
        if (ComboShape.SelectedItem is GraphicShapePreset sh)
        {
            _current.ShapePresetId = sh.Id;
            _current.Shape = sh.BaseShape;
        }

        _current.XPercent = SliderX.Value;
        _current.YPercent = SliderY.Value;
        _current.WidthPercent = SliderW.Value;
        _current.HeightPercent = SliderH.Value;
        _current.FontSize = SliderSize.Value;
        _current.ScrollSpeed = SliderSpeed.Value;
        _current.GraphicPlaced = true;
        if (_current.Motion == GraphicMotion.Scroll)
            _current.Type = SourceType.ScrollingTicker;
        else if (_current.Type == SourceType.ScrollingTicker)
            _current.Type = SourceType.Text;

        PanelTickerTemplate.Visibility = _current.Type == SourceType.ScrollingTicker ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowPreview()
    {
        if (_loading || !IsLoaded)
            return;
        WriteCurrent();
        if (_current == null)
        {
            _preview.Stop();
            PreviewCanvas.Children.Clear();
            return;
        }

        // Toujours prévisualiser l'élément sélectionné même s'il est actuellement retiré de l'antenne
        var clone = _current.Clone(newId: false);
        clone.IsVisible = true;
        _preview.Paint(PreviewCanvas, [clone]);
    }
}
