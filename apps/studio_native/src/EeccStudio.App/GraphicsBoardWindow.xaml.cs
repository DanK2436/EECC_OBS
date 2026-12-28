using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using EeccStudio.Core.Models;
using Microsoft.Win32;

namespace EeccStudio;

public partial class GraphicsBoardWindow : Window
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private readonly StudioScene _scene;
    private readonly OverlayPlayback _preview = new();
    private List<OverlayTemplate> _templates = [];
    private StudioSource? _current;
    private bool _loading;

    // Choix d'habillage de l'élément en cours (identifiants du catalogue).
    private string _styleId = "";
    private string _shapeId = "";
    private string _motionId = "";
    private string _exitMotionId = "";

    public event Action? Applied;

    public GraphicsBoardWindow(StudioScene scene, StudioSource? focus = null)
    {
        InitializeComponent();
        _scene = scene;

        LblStyleCount.Text = $"Style ({GraphicPresetCatalog.ProStyles.Count()} Pro · {GraphicPresetCatalog.Styles.Count} au total)";
        LblShapeCount.Text = $"Forme ({GraphicPresetCatalog.ProShapes.Count()} Pro · {GraphicPresetCatalog.Shapes.Count} au total)";
        LblMotionCount.Text = $"Animation d'entrée ({GraphicPresetCatalog.ProMotions.Count()} Pro · {GraphicPresetCatalog.Motions.Count} au total)";

        ComboTickerTemplate.ItemsSource = GraphicPresetCatalog.TickerTemplates;
        ComboTickerTemplate.DisplayMemberPath = nameof(TickerTemplatePreset.Name);
        ReloadTemplates();

        Loaded += (_, _) =>
        {
            PreviewCanvas.SizeChanged += (_, _) => ShowPreview();
            RefreshList(focus);
        };
        Closed += (_, _) => _preview.Stop();
        TxtName.TextChanged += (_, _) => ShowPreview();
        TxtPrimary.TextChanged += (_, _) => ShowPreview();
        TxtSecondary.TextChanged += (_, _) => ShowPreview();
    }

    private void RefreshList(StudioSource? focus)
    {
        var items = _scene.Sources.Where(GraphicPlacement.IsGraphic).ToList();
        ListGraphics.ItemsSource = items;
        if (focus != null && items.Contains(focus))
            ListGraphics.SelectedItem = focus;
        else if (items.Count > 0)
            ListGraphics.SelectedIndex = 0;
        else
            ListGraphics_SelectionChanged(ListGraphics, null);
    }

    private void ListGraphics_SelectionChanged(object sender, SelectionChangedEventArgs? e)
    {
        if (ListGraphics.SelectedItem is not StudioSource source)
        {
            _current = null;
            _preview.Stop();
            GuideCanvas.Children.Clear();
            return;
        }

        _loading = true;
        _current = source;
        GraphicPlacement.Ensure(source);
        TxtName.Text = source.Name;
        TxtPrimary.Text = source.TextContent;
        TxtSecondary.Text = source.SecondaryText;

        _styleId = GraphicPresetCatalog.FindStyle(source.StylePresetId, source.TextStyle).Id;
        _shapeId = GraphicPresetCatalog.FindShape(source.ShapePresetId, source.Shape).Id;
        _motionId = GraphicPresetCatalog.FindMotion(source.MotionPresetId, source.Motion).Id;
        _exitMotionId = source.ExitMotionPresetId ?? "";
        UpdatePickerButtons();

        SliderX.Value = source.XPercent;
        SliderY.Value = source.YPercent;
        SliderW.Value = Math.Clamp(source.WidthPercent, SliderW.Minimum, SliderW.Maximum);
        SliderH.Value = Math.Clamp(source.HeightPercent, SliderH.Minimum, SliderH.Maximum);
        SliderSize.Value = source.FontSize > 0 ? source.FontSize : 16;
        SliderSpeed.Value = source.ScrollSpeed;

        ComboDynamic.SelectedIndex = source.DynamicKind switch
        {
            "clock" => 1,
            "countdown" => 2,
            "stopwatch" => 3,
            _ => 0,
        };
        ChkSeconds.IsChecked = source.ClockShowSeconds;
        TxtCountdown.Text = source.CountdownTarget.HasValue
            ? source.CountdownTarget.Value.Date == DateTime.Today
                ? source.CountdownTarget.Value.ToString("HH:mm", French)
                : source.CountdownTarget.Value.ToString("dd/MM/yyyy HH:mm", French)
            : "";

        var image = source.Type == SourceType.Image;
        var isTicker = source.Type == SourceType.ScrollingTicker;
        PanelTickerTemplate.Visibility = isTicker ? Visibility.Visible : Visibility.Collapsed;
        ComboTickerTemplate.SelectedItem = isTicker && !string.IsNullOrWhiteSpace(source.TickerTemplateId)
            ? GraphicPresetCatalog.TickerTemplates.FirstOrDefault(t => t.Id == source.TickerTemplateId)
            : null;

        LblPrimary.Text = image ? "Légende" : "Texte";
        LblSecondary.Visibility = image || isTicker ? Visibility.Collapsed : Visibility.Visible;
        TxtSecondary.Visibility = image || isTicker ? Visibility.Collapsed : Visibility.Visible;
        PanelDynamic.Visibility = image ? Visibility.Collapsed : Visibility.Visible;
        BtnBrowse.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
        UpdateDynamicPanel();
        _loading = false;
        _preview.ResetAnimations();
        ShowPreview();
    }

    private void UpdatePickerButtons()
    {
        var style = GraphicPresetCatalog.FindStyle(_styleId, GraphicTextStyle.Classic);
        var shape = GraphicPresetCatalog.FindShape(_shapeId, GraphicShape.Rectangle);
        var motion = GraphicPresetCatalog.FindMotion(_motionId, GraphicMotion.Fade);
        BtnStyle.Content = (style.IsPro ? "★ " : "") + style.Name;
        BtnShape.Content = (shape.IsPro ? "★ " : "") + shape.Name;
        BtnMotion.Content = (motion.IsPro ? "★ " : "") + motion.Name;
        BtnExitMotion.Content = string.IsNullOrWhiteSpace(_exitMotionId)
            ? "Automatique (miroir de l'entrée)"
            : GraphicPresetCatalog.FindMotion(_exitMotionId, GraphicMotion.Fade).Name;
    }

    // ------------------------------------------------------------------
    // Sélecteurs à vignettes

    private string? Pick(PresetPickerKind kind, string currentId)
    {
        if (_current == null)
            return null;
        WriteCurrent();
        var picker = new PresetPickerWindow(kind, currentId, _current) { Owner = this };
        return picker.ShowDialog() == true ? picker.SelectedId : null;
    }

    private void PickStyle_Click(object sender, RoutedEventArgs e)
    {
        if (Pick(PresetPickerKind.Style, _styleId) is { Length: > 0 } id)
        {
            _styleId = id;
            UpdatePickerButtons();
            ShowPreview();
        }
    }

    private void PickShape_Click(object sender, RoutedEventArgs e)
    {
        if (Pick(PresetPickerKind.Shape, _shapeId) is { Length: > 0 } id)
        {
            _shapeId = id;
            UpdatePickerButtons();
            ShowPreview();
        }
    }

    private void PickMotion_Click(object sender, RoutedEventArgs e)
    {
        if (Pick(PresetPickerKind.Motion, _motionId) is { Length: > 0 } id)
        {
            _motionId = id;
            UpdatePickerButtons();
            _preview.ResetAnimations();
            ShowPreview();
        }
    }

    private void PickExitMotion_Click(object sender, RoutedEventArgs e)
    {
        // Chaîne vide = sortie automatique (miroir de l'entrée).
        if (Pick(PresetPickerKind.ExitMotion, _exitMotionId) is { } id)
        {
            _exitMotionId = id;
            UpdatePickerButtons();
            ShowPreview();
        }
    }

    private void Replay_Click(object sender, RoutedEventArgs e)
    {
        _preview.ResetAnimations();
        ShowPreview();
    }

    // ------------------------------------------------------------------
    // Texte dynamique

    private void Dynamic_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
            return;
        UpdateDynamicPanel();
        ShowPreview();
    }

    private string SelectedDynamicKind() =>
        (ComboDynamic.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void UpdateDynamicPanel()
    {
        var kind = SelectedDynamicKind();
        PanelCountdown.Visibility = kind == "countdown" ? Visibility.Visible : Visibility.Collapsed;
        ChkSeconds.Visibility = kind == "clock" ? Visibility.Visible : Visibility.Collapsed;
        LblDynamicHint.Visibility = kind.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LblDynamicHint.Text = kind switch
        {
            "countdown" => "Écrivez {time} dans le texte pour placer le décompte (ex. « Le culte commence dans {time} »). Le décompte s'arrête à 00:00.",
            "stopwatch" => "Le chronomètre démarre au clic sur « Afficher à l'écran ». Écrivez {time} pour le placer dans le texte (ex. « Prédication · {time} »).",
            _ => "Écrivez {time} dans le texte pour placer l'heure (ex. « Il est {time} »). Sans texte, seule l'heure s'affiche.",
        };
    }

    /// <summary>Lit « 09:30 » (aujourd'hui, ou demain si l'heure est passée) ou « 25/12/2026 09:30 ».</summary>
    private static DateTime? ParseCountdown(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return null;
        if (TimeSpan.TryParseExact(text, [@"hh\:mm", @"h\:mm", @"hh\hmm", @"h\hmm"], French, out var time))
        {
            var target = DateTime.Today + time;
            return target < DateTime.Now.AddMinutes(-1) ? target.AddDays(1) : target;
        }
        if (DateTime.TryParseExact(text, ["dd/MM/yyyy HH:mm", "d/M/yyyy H:mm", "dd/MM/yyyy"], French, DateTimeStyles.AllowWhiteSpaces, out var date))
            return date;
        return DateTime.TryParse(text, French, DateTimeStyles.AllowWhiteSpaces, out var any) ? any : null;
    }

    // ------------------------------------------------------------------
    // Création d'habillages

    private void ComboTickerTemplate_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _current == null) return;
        if (ComboTickerTemplate.SelectedItem is not TickerTemplatePreset tpl) return;

        _loading = true;
        _current.TickerTemplateId = tpl.Id;
        if (string.IsNullOrWhiteSpace(TxtPrimary.Text) || GraphicPresetCatalog.TickerTemplates.Any(t => t.SampleText == TxtPrimary.Text))
            TxtPrimary.Text = tpl.SampleText;
        _styleId = tpl.StylePresetId;
        _motionId = tpl.MotionPresetId;
        _shapeId = tpl.ShapePresetId;
        SliderSpeed.Value = tpl.DefaultSpeed;
        UpdatePickerButtons();
        _loading = false;
        _preview.ResetAnimations();
        ShowPreview();
    }

    private void AddStill_Click(object sender, RoutedEventArgs e) => Add(new StudioSource
    {
        Name = "Titre",
        Type = SourceType.Text,
        TextContent = "Nouveau titre",
        SecondaryText = "Église EECC",
        TextStyle = GraphicTextStyle.LowerThird,
        StylePresetId = "pro_broadcast_bleu_eecc",
        ShapePresetId = "pro_lefttab",
        MotionPresetId = "pro_broadcast",
        IsVisible = false,
    });

    private void AddScroll_Click(object sender, RoutedEventArgs e)
    {
        var tpl = GraphicPresetCatalog.TickerTemplates[0];
        Add(new StudioSource
        {
            Name = "Texte défilant",
            Type = SourceType.ScrollingTicker,
            TextContent = tpl.SampleText,
            StylePresetId = tpl.StylePresetId,
            MotionPresetId = tpl.MotionPresetId,
            ShapePresetId = tpl.ShapePresetId,
            TickerTemplateId = tpl.Id,
            ScrollSpeed = tpl.DefaultSpeed,
            IsVisible = false,
        });
    }

    private void AddClock_Click(object sender, RoutedEventArgs e)
    {
        var source = new StudioSource
        {
            Name = "Horloge",
            Type = SourceType.Text,
            TextContent = "",
            DynamicKind = "clock",
            StylePresetId = "pro_cartouche_bleu_eecc",
            ShapePresetId = "pro_pill",
            MotionPresetId = "pro_pop",
            IsVisible = false,
            GraphicPlaced = true,
            XPercent = 84,
            YPercent = 4,
            WidthPercent = 13,
            HeightPercent = 8,
            FontSize = 20,
        };
        Add(source);
    }

    private void AddVerse_Click(object sender, RoutedEventArgs e)
    {
        var window = new BibleVersePickerWindow(_scene) { Owner = this };
        window.Applied += () =>
        {
            Applied?.Invoke();
            RefreshList(_scene.Sources.LastOrDefault(s => s.Type == SourceType.BibleVerse));
        };
        window.ShowDialog();
    }

    private void AddImage_Click(object sender, RoutedEventArgs e)
    {
        var source = new StudioSource
        {
            Name = "Image",
            Type = SourceType.Image,
            ShapePresetId = "pro_rounded",
            MotionPresetId = "pro_fade",
            IsVisible = false,
        };
        if (PickImage(source))
            Add(source);
    }

    /// <summary>Ajoute un habillage à la scène, sans l'afficher : « Afficher à l'écran » le fait apparaître.</summary>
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
        // Aimant au milieu pendant qu'on fait glisser un curseur de position (pas au clavier).
        if (!_loading && Mouse.LeftButton == MouseButtonState.Pressed)
        {
            if (ReferenceEquals(sender, SliderX))
                SnapToCenter(SliderX, SliderW.Value);
            else if (ReferenceEquals(sender, SliderY))
                SnapToCenter(SliderY, SliderH.Value);
        }
        LblX.Text = $"X  {SliderX.Value:0}";
        LblY.Text = $"Y  {SliderY.Value:0}";
        LblW.Text = $"Largeur  {SliderW.Value:0}";
        LblH.Text = $"Hauteur  {SliderH.Value:0}";
        LblSize.Text = $"Taille du texte  {SliderSize.Value:0}";
        LblSpeed.Text = $"Vitesse  {SliderSpeed.Value:0}";
        ShowPreview();
    }

    private static void SnapToCenter(Slider slider, double size)
    {
        var centered = 50 - size / 2;
        if (slider.Value != centered && Math.Abs(slider.Value - centered) <= GraphicEditing.Snap)
            slider.Value = centered;
    }

    // ------------------------------------------------------------------
    // Antenne

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        WriteCurrent();
        if (_current.DynamicKind == "countdown" && !_current.CountdownTarget.HasValue)
        {
            MessageBox.Show(this, "Indiquez l'heure du début (par exemple 09:30) pour le compte à rebours.", "Compte à rebours",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_current.DynamicKind == "stopwatch")
            _current.StopwatchStartedAt = DateTime.Now;
        _current.IsVisible = true;
        _current.GraphicPlaced = true;
        Applied?.Invoke();
        ListGraphics.Items.Refresh();
        ShowPreview();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
            return;
        // Masquer de l'écran sans supprimer de la scène : l'animation de sortie se joue.
        WriteCurrent();
        _current.IsVisible = false;
        Applied?.Invoke();
        var clone = _current.Clone(newId: false);
        clone.IsVisible = false;
        _preview.Paint(PreviewCanvas, [clone]);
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

    // ------------------------------------------------------------------
    // Modèles enregistrés

    private void ReloadTemplates(string? select = null)
    {
        _templates = OverlayTemplateStore.Load().OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        ComboTemplates.ItemsSource = _templates;
        ComboTemplates.SelectedItem = _templates.FirstOrDefault(t => t.Name == select) ?? _templates.FirstOrDefault();
    }

    private void SaveTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
            return;
        WriteCurrent();
        var name = PromptWindow.Ask(this, "Enregistrer comme modèle", "Nom du modèle :", _current.Name);
        if (string.IsNullOrWhiteSpace(name))
            return;
        name = name.Trim();
        var existing = _templates.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.CurrentCultureIgnoreCase));
        if (existing != null && MessageBox.Show(this, $"Le modèle « {name} » existe déjà. Le remplacer ?", "Modèles",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        var list = _templates.Where(t => !ReferenceEquals(t, existing)).ToList();
        list.Add(OverlayTemplateStore.Capture(name, _current));
        try
        {
            OverlayTemplateStore.Save(list);
            ReloadTemplates(name);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Impossible d'enregistrer le modèle : " + ex.Message, "Modèles", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UseTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (ComboTemplates.SelectedItem is not OverlayTemplate template)
            return;
        var source = OverlayTemplateStore.Instantiate(template);
        source.IsVisible = false;
        _scene.Sources.Add(source);
        RefreshList(source);
    }

    private void DeleteTemplate_Click(object sender, RoutedEventArgs e)
    {
        if (ComboTemplates.SelectedItem is not OverlayTemplate template)
            return;
        if (MessageBox.Show(this, $"Supprimer le modèle « {template.Name} » ?", "Modèles",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try
        {
            OverlayTemplateStore.Save(_templates.Where(t => !ReferenceEquals(t, template)));
            ReloadTemplates();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Impossible de supprimer le modèle : " + ex.Message, "Modèles", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ------------------------------------------------------------------

    private void WriteCurrent()
    {
        if (_current == null)
            return;
        _current.Name = string.IsNullOrWhiteSpace(TxtName.Text) ? _current.Name : TxtName.Text.Trim();
        _current.TextContent = TxtPrimary.Text;
        _current.SecondaryText = TxtSecondary.Text;

        var style = GraphicPresetCatalog.FindStyle(_styleId, _current.TextStyle);
        _current.StylePresetId = style.Id;
        _current.TextStyle = style.BaseStyle;
        var motion = GraphicPresetCatalog.FindMotion(_motionId, _current.Motion);
        _current.MotionPresetId = motion.Id;
        // Le type « défilant » garde son mouvement de défilement continu.
        _current.Motion = _current.Type == SourceType.ScrollingTicker ? GraphicMotion.Scroll : motion.BaseMotion;
        var shape = GraphicPresetCatalog.FindShape(_shapeId, _current.Shape);
        _current.ShapePresetId = shape.Id;
        _current.Shape = shape.BaseShape;
        _current.ExitMotionPresetId = _exitMotionId;

        _current.XPercent = SliderX.Value;
        _current.YPercent = SliderY.Value;
        _current.WidthPercent = SliderW.Value;
        _current.HeightPercent = SliderH.Value;
        _current.FontSize = SliderSize.Value;
        _current.ScrollSpeed = SliderSpeed.Value;
        _current.GraphicPlaced = true;

        if (_current.Type != SourceType.Image)
        {
            var kind = SelectedDynamicKind();
            if (kind != _current.DynamicKind)
                _current.StopwatchStartedAt = null;
            _current.DynamicKind = kind;
            _current.ClockShowSeconds = ChkSeconds.IsChecked == true;
            _current.CountdownTarget = kind == "countdown" ? ParseCountdown(TxtCountdown.Text) : null;
        }
    }

    private void ShowPreview()
    {
        if (_loading || !IsLoaded)
            return;
        WriteCurrent();
        GuideCanvas.Children.Clear();
        if (_current == null)
        {
            _preview.Stop();
            return;
        }
        CenterGuides.Draw(GuideCanvas, PreviewCanvas.Width, PreviewCanvas.Height, _current, always: true, marker: false);

        // Toujours prévisualiser l'élément sélectionné, même s'il est retiré de l'antenne.
        var clone = _current.Clone(newId: false);
        clone.IsVisible = true;
        if (clone.DynamicKind == "stopwatch" && !clone.StopwatchStartedAt.HasValue)
            clone.StopwatchStartedAt = DateTime.Now;
        _preview.Paint(PreviewCanvas, [clone]);
    }
}
