using EeccStudio.Core.Models;
using Xunit;

namespace EeccStudio.Core.Tests;

public class GraphicEditingTests
{
    [Fact]
    public void DroppedImage_KeepsItsProportions_AndStaysOnScreen()
    {
        var square = GraphicEditing.PlaceDropped(500, 500, 50, 50);
        Assert.Equal(30, square.Width, 3);
        // Une image carrée reste carrée à l'écran : 30 % de 1920 = 576 px = 53,3 % de 1080.
        Assert.Equal(square.Width * 19.2, square.Height * 10.8, 3);
        Assert.Equal(35, square.X, 3);

        var corner = GraphicEditing.PlaceDropped(1600, 900, 100, 100);
        Assert.Equal((70.0, 70.0), (Math.Round(corner.X, 3), Math.Round(corner.Y, 3)));

        var tall = GraphicEditing.PlaceDropped(100, 1000, 50, 50);
        Assert.Equal(90, tall.Height, 3);
        Assert.Equal(tall.Width * 19.2 * 10, tall.Height * 10.8, 3);
    }

    [Fact]
    public void Center_IsReachedBySnapping_AndReportedPerDirection()
    {
        // Lâché à 1 % du milieu en largeur : aimanté, donc « centré en largeur » seulement.
        var near = GraphicEditing.Move(29, 70, 40, 16);
        Assert.Equal((true, false), GraphicEditing.AtCenter(near.X, near.Y, 40, 16));

        var both = GraphicEditing.Move(30.8, 41.2, 40, 16);
        Assert.Equal((true, true), GraphicEditing.AtCenter(both.X, both.Y, 40, 16));

        Assert.Equal((false, false), GraphicEditing.AtCenter(10, 10, 40, 16));
    }

    [Fact]
    public void Click_PicksTheTopmostVisibleGraphic()
    {
        var below = Image(0, 0, 50, 50);
        var above = Image(10, 10, 20, 20);
        var hidden = Image(10, 10, 20, 20);
        hidden.IsVisible = false;
        var camera = new StudioSource { Type = SourceType.MobileCamera, WidthPercent = 100, HeightPercent = 100 };
        var list = new[] { camera, below, above, hidden };

        Assert.Same(above, GraphicEditing.HitTest(list, 15, 15));
        Assert.Same(below, GraphicEditing.HitTest(list, 40, 40));
        Assert.Null(GraphicEditing.HitTest(list, 80, 80));   // la caméra n'est pas un habillage
    }

    [Fact]
    public void Move_SnapsToEdgesAndCentre()
    {
        Assert.Equal((0.0, 80.0), GraphicEditing.Move(0.9, 79.2, 20, 20));
        Assert.Equal((40.0, 40.0), GraphicEditing.Move(40.8, 39.1, 20, 20));
        Assert.Equal((95.0, -15.0), GraphicEditing.Move(300, -300, 20, 20));
    }

    [Fact]
    public void Resize_KeepsImageProportions()
    {
        var (w, h) = GraphicEditing.Resize(20, 10, 40, 11, keepRatio: true);
        Assert.Equal((40.0, 20.0), (w, h));

        var free = GraphicEditing.Resize(20, 10, 40, 11, keepRatio: false);
        Assert.Equal((40.0, 11.0), free);

        var tiny = GraphicEditing.Resize(20, 10, -5, -5, keepRatio: true);
        Assert.True(tiny.Width >= 3 && tiny.Height >= 3);
    }

    private static StudioSource Image(double x, double y, double w, double h) =>
        new() { Type = SourceType.Image, XPercent = x, YPercent = y, WidthPercent = w, HeightPercent = h };
}
