using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using EeccStudio.Core.Models;

namespace EeccStudio;

/// <summary>
/// Édition directe sur le moniteur Aperçu : glisser une image depuis l'explorateur, la
/// sélectionner, la déplacer, la redimensionner (coin bas-droit ou molette). Des axes montrent
/// le milieu de l'écran pendant qu'on place un élément. La scène est
/// dessinée en 960 × 540, au même format que le direct : ce qu'on place est ce qui est diffusé.
/// </summary>
public sealed class PreviewEditor
{
    // En unités de la scène 960 × 540, qui est affichée réduite.
    private const double HandleSize = 22;

    private readonly FrameworkElement _stage;
    private readonly Canvas _outline;
    private readonly Func<StudioScene?> _scene;
    private readonly Func<bool> _locked;

    private StudioSource? _selected;
    private StudioSource? _dragged;
    private bool _resizing;
    private Point _start;
    private (double X, double Y, double W, double H) _before;

    /// <summary>La source choisie à la souris.</summary>
    public event Action<StudioSource?>? Selected;

    /// <summary>La scène doit être redessinée (pendant un glissement).</summary>
    public event Action? Redraw;

    /// <summary>Un déplacement ou un redimensionnement est terminé : (libellé, annuler, rétablir).</summary>
    public event Action<string, Action, Action>? Changed;

    /// <summary>Une image a été déposée et doit être ajoutée à la scène.</summary>
    public event Action<StudioSource>? ImageDropped;

    public PreviewEditor(FrameworkElement stage, Canvas outline, Func<StudioScene?> scene, Func<bool> locked)
    {
        _stage = stage;
        _outline = outline;
        _scene = scene;
        _locked = locked;

        stage.AllowDrop = true;
        stage.Focusable = true;
        stage.DragOver += OnDragOver;
        stage.DragLeave += (_, _) => Refresh();
        stage.Drop += OnDrop;
        stage.MouseLeftButtonDown += (_, e) => e.Handled = PointerDown(e.GetPosition(stage));
        stage.MouseMove += (_, e) => PointerMove(e.GetPosition(stage));
        stage.MouseLeftButtonUp += (_, _) => PointerUp();
        stage.LostMouseCapture += (_, _) => Finish();
        stage.MouseWheel += (_, e) => e.Handled = Wheel(e.GetPosition(stage), e.Delta);
    }

    /// <summary>Choix fait depuis la liste des sources.</summary>
    public void Select(StudioSource? source)
    {
        _selected = source != null && GraphicPlacement.IsGraphic(source) ? source : null;
        Refresh();
    }

    /// <summary>Redessine le contour de sélection.</summary>
    public void Refresh()
    {
        _outline.Children.Clear();
        var scene = _scene();
        if (_selected == null || scene == null || !scene.Sources.Contains(_selected) || !_selected.IsVisible)
            return;

        var (width, height) = Size();
        var x = width * _selected.XPercent / 100;
        var y = height * _selected.YPercent / 100;
        var w = width * _selected.WidthPercent / 100;
        var h = height * _selected.HeightPercent / 100;

        // Les deux axes pendant un déplacement ; au repos, seulement celui sur lequel on est centré.
        CenterGuides.Draw(_outline, width, height, _selected, always: _dragged != null, marker: _dragged != null);

        var frame = new Rectangle
        {
            Width = Math.Max(1, w),
            Height = Math.Max(1, h),
            Stroke = Brushes.White,
            StrokeThickness = 3,
            StrokeDashArray = [4, 3],
        };
        Canvas.SetLeft(frame, x);
        Canvas.SetTop(frame, y);
        _outline.Children.Add(frame);

        if (_selected.IsLocked || _locked())
            return;
        var handle = new Rectangle
        {
            Width = HandleSize,
            Height = HandleSize,
            Fill = new SolidColorBrush(Color.FromRgb(0x20, 0x89, 0xE6)),
            Stroke = Brushes.White,
            StrokeThickness = 2,
        };
        Canvas.SetLeft(handle, x + w - HandleSize / 2);
        Canvas.SetTop(handle, y + h - HandleSize / 2);
        _outline.Children.Add(handle);
    }

    private (double Width, double Height) Size() => (Math.Max(1, _stage.ActualWidth), Math.Max(1, _stage.ActualHeight));

    private (double X, double Y) Percent(Point point)
    {
        var (width, height) = Size();
        return (point.X / width * 100, point.Y / height * 100);
    }

    private bool OnHandle(Point point)
    {
        if (_selected == null)
            return false;
        var (width, height) = Size();
        var corner = new Point(
            width * (_selected.XPercent + _selected.WidthPercent) / 100,
            height * (_selected.YPercent + _selected.HeightPercent) / 100);
        return Math.Abs(point.X - corner.X) <= HandleSize && Math.Abs(point.Y - corner.Y) <= HandleSize;
    }

    /// <summary>Clic sur la scène, en unités de la scène. Vrai si un déplacement commence.</summary>
    public bool PointerDown(Point point)
    {
        var scene = _scene();
        if (scene == null || _locked())
            return false;

        var resizing = OnHandle(point) && _selected is { IsLocked: false } && scene.Sources.Contains(_selected);
        var percent = Percent(point);
        var target = resizing ? _selected : GraphicEditing.HitTest(scene.Sources, percent.X, percent.Y);

        _selected = target;
        Selected?.Invoke(target);
        Refresh();
        if (target == null || target.IsLocked)
            return false;

        _dragged = target;
        _resizing = resizing;
        _start = point;
        _before = Box(target);
        _stage.CaptureMouse();
        Refresh();
        return true;
    }

    public void PointerMove(Point point)
    {
        if (_dragged == null)
        {
            var percent = Percent(point);
            var scene = _scene();
            _stage.Cursor = _locked() || scene == null ? Cursors.Arrow
                : OnHandle(point) && _selected?.IsLocked == false ? Cursors.SizeNWSE
                : GraphicEditing.HitTest(scene.Sources, percent.X, percent.Y) != null ? Cursors.SizeAll
                : Cursors.Arrow;
            return;
        }

        var (width, height) = Size();
        var dx = (point.X - _start.X) / width * 100;
        var dy = (point.Y - _start.Y) / height * 100;
        if (_resizing)
        {
            var size = GraphicEditing.Resize(_before.W, _before.H, _before.W + dx, _before.H + dy,
                keepRatio: _dragged.Type == SourceType.Image && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            _dragged.WidthPercent = size.Width;
            _dragged.HeightPercent = size.Height;
        }
        else
        {
            var moved = GraphicEditing.Move(_before.X + dx, _before.Y + dy, _before.W, _before.H);
            _dragged.XPercent = moved.X;
            _dragged.YPercent = moved.Y;
        }

        Redraw?.Invoke();
        Refresh();
    }

    public void PointerUp()
    {
        if (_dragged == null)
            return;
        _stage.ReleaseMouseCapture();
        Finish();
    }

    private void Finish()
    {
        var source = _dragged;
        _dragged = null;
        if (source == null)
            return;
        Commit(_resizing ? "Redimensionner" : "Déplacer", source, _before, Box(source));
        Refresh();
    }

    /// <summary>Molette sur l'élément sélectionné : agrandit ou réduit. Vrai si elle a servi.</summary>
    public bool Wheel(Point point, int delta)
    {
        var source = _selected;
        if (source == null || source.IsLocked || _locked() || _dragged != null)
            return false;
        var percent = Percent(point);
        var scene = _scene();
        if (scene == null || !ReferenceEquals(GraphicEditing.HitTest(scene.Sources, percent.X, percent.Y), source))
            return false;

        var before = Box(source);
        var factor = delta > 0 ? 1.06 : 1 / 1.06;
        var size = GraphicEditing.Resize(before.W, before.H, before.W * factor, before.H * factor, keepRatio: true);
        // L'agrandissement se fait autour du centre.
        var after = (before.X - (size.Width - before.W) / 2, before.Y - (size.Height - before.H) / 2, size.Width, size.Height);
        Apply(source, after);
        Commit("Redimensionner", source, before, after);
        return true;
    }

    private void Commit(string label, StudioSource source, (double, double, double, double) before, (double, double, double, double) after)
    {
        if (before == after)
            return;
        Changed?.Invoke(label, () => Apply(source, before), () => Apply(source, after));
    }

    private static (double X, double Y, double W, double H) Box(StudioSource source) =>
        (source.XPercent, source.YPercent, source.WidthPercent, source.HeightPercent);

    private void Apply(StudioSource source, (double X, double Y, double W, double H) box)
    {
        source.XPercent = box.X;
        source.YPercent = box.Y;
        source.WidthPercent = box.W;
        source.HeightPercent = box.H;
        Redraw?.Invoke();
        Refresh();
    }

    private static string[] ImagesOf(IDataObject data) =>
        data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(GraphicEditing.IsSupportedImage).ToArray()
            : [];

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_locked() && _scene() != null && ImagesOf(e.Data).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        Refresh();
        if (e.Effects == DragDropEffects.None)
            return;
        // Pendant le glissement d'un fichier : les axes, aimantés comme au dépôt.
        var (width, height) = Size();
        var drop = Percent(e.GetPosition(_stage));
        var vertical = Math.Abs(drop.X - 50) <= GraphicEditing.Snap;
        var horizontal = Math.Abs(drop.Y - 50) <= GraphicEditing.Snap;
        var center = new Point(vertical ? width / 2 : width * drop.X / 100, horizontal ? height / 2 : height * drop.Y / 100);
        CenterGuides.Draw(_outline, width, height, center, vertical, horizontal, always: true, marker: true);
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_locked() || _scene() == null)
            return;
        var drop = Percent(e.GetPosition(_stage));
        var offset = 0.0;
        foreach (var file in ImagesOf(e.Data))
        {
            try
            {
                int pixelWidth, pixelHeight;
                using (var stream = File.OpenRead(file))
                {
                    var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    pixelWidth = frame.PixelWidth;
                    pixelHeight = frame.PixelHeight;
                }
                var box = GraphicEditing.PlaceDropped(pixelWidth, pixelHeight, drop.X + offset, drop.Y + offset);
                // Même aimantation qu'au déplacement : lâchée près du milieu, l'image s'y place.
                (box.X, box.Y) = GraphicEditing.Move(box.X, box.Y, box.Width, box.Height);
                var source = new StudioSource
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(file),
                    Type = SourceType.Image,
                    ImagePath = file,
                    GraphicPlaced = true,
                    Shape = GraphicShape.Rectangle,
                    Motion = GraphicMotion.Still,
                    XPercent = box.X,
                    YPercent = box.Y,
                    WidthPercent = box.Width,
                    HeightPercent = box.Height,
                };
                _selected = source;
                ImageDropped?.Invoke(source);
                offset += 4;
            }
            catch (Exception ex)
            {
                App.WriteLog("Image déposée illisible : " + file + " " + ex.Message);
                MessageBox.Show("Cette image est illisible :\n" + file, "Ajouter une image", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        Refresh();
    }
}
