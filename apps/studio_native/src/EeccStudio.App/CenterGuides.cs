using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using EeccStudio.Core.Models;

namespace EeccStudio;

/// <summary>
/// Axes du milieu de l'écran, dessinés sur le moniteur de la régie (jamais dans le direct) :
/// discrets pendant un déplacement, roses et pleins quand l'habillage est au milieu.
/// </summary>
internal static class CenterGuides
{
    private static readonly Brush Idle = Frozen(Color.FromArgb(150, 255, 255, 255));
    private static readonly Brush Centered = Frozen(Color.FromRgb(0xFF, 0x2D, 0x87));

    /// <summary>Axes pour un habillage occupant cette boîte (en % de l'écran).</summary>
    public static void Draw(Canvas layer, double width, double height, StudioSource source, bool always, bool marker)
    {
        var (vertical, horizontal) = GraphicEditing.AtCenter(source.XPercent, source.YPercent, source.WidthPercent, source.HeightPercent);
        Draw(layer, width, height,
            new Point(width * (source.XPercent + source.WidthPercent / 2) / 100, height * (source.YPercent + source.HeightPercent / 2) / 100),
            vertical, horizontal, always, marker);
    }

    /// <param name="center">Centre de l'élément, en unités de la scène.</param>
    /// <param name="always">Montrer les deux axes même quand rien n'est centré.</param>
    /// <param name="marker">Montrer le centre de l'élément (pendant un glissement).</param>
    public static void Draw(Canvas layer, double width, double height, Point center, bool vertical, bool horizontal, bool always, bool marker)
    {
        if (always || vertical)
            layer.Children.Add(Axis(width / 2, 0, width / 2, height, vertical));
        if (always || horizontal)
            layer.Children.Add(Axis(0, height / 2, width, height / 2, horizontal));

        if (marker)
        {
            // Repère du centre de l'élément, à amener sur les axes.
            var dot = new Ellipse { Width = 12, Height = 12, Fill = vertical && horizontal ? Centered : Brushes.White, Stroke = Centered, StrokeThickness = 2 };
            Canvas.SetLeft(dot, center.X - 6);
            Canvas.SetTop(dot, center.Y - 6);
            layer.Children.Add(dot);
        }

        if (!vertical && !horizontal)
            return;
        var label = new Border
        {
            Background = Centered,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 2, 8, 3),
            Child = new TextBlock
            {
                Text = vertical && horizontal ? "Au milieu" : vertical ? "Centré en largeur" : "Centré en hauteur",
                Foreground = Brushes.White,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
            },
        };
        Canvas.SetLeft(label, width / 2 + 8);
        Canvas.SetTop(label, 8);
        layer.Children.Add(label);
    }

    private static Line Axis(double x1, double y1, double x2, double y2, bool centered) => new()
    {
        X1 = x1,
        Y1 = y1,
        X2 = x2,
        Y2 = y2,
        Stroke = centered ? Centered : Idle,
        StrokeThickness = centered ? 3 : 1.5,
        StrokeDashArray = centered ? null : [6, 5],
    };

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
