namespace EeccStudio.Core.Models;

/// <summary>
/// Placement des images et habillages à la souris, en pourcentage de l'écran diffusé (16:9) :
/// dépôt d'un fichier, sélection, déplacement avec aimantation et redimensionnement.
/// </summary>
public static class GraphicEditing
{
    /// <summary>Distance d'aimantation aux bords et au centre, en pourcentage de l'écran.</summary>
    public const double Snap = 1.5;

    /// <summary>Écart, en pourcentage, sous lequel un élément est dit « au milieu ».</summary>
    private const double CenterTolerance = 0.05;

    private const double MinWidth = 3;
    private const double MinHeight = 3;

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];

    /// <summary>Fichiers que la régie sait afficher et incruster dans le direct.</summary>
    public static bool IsSupportedImage(string path) =>
        ImageExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Place une image déposée : 30 % de la largeur, proportions conservées (90 % de la hauteur au plus),
    /// centrée sur le point de dépôt et entièrement visible.
    /// </summary>
    public static (double X, double Y, double Width, double Height) PlaceDropped(int pixelWidth, int pixelHeight, double dropX, double dropY)
    {
        var ratio = pixelWidth > 0 && pixelHeight > 0 ? (double)pixelHeight / pixelWidth : 9.0 / 16.0;
        var width = 30.0;
        // Sur un écran 16:9, 1 % de largeur vaut 16/9 fois 1 % de hauteur.
        var height = width * ratio * 16.0 / 9.0;
        if (height > 90)
        {
            height = 90;
            width = height * 9.0 / 16.0 / ratio;
        }

        var x = Math.Clamp(dropX - width / 2, 0, 100 - width);
        var y = Math.Clamp(dropY - height / 2, 0, 100 - height);
        return (x, y, width, height);
    }

    /// <summary>L'habillage visible le plus au-dessus sous le point (le dernier de la liste est devant).</summary>
    public static StudioSource? HitTest(IReadOnlyList<StudioSource> sources, double x, double y)
    {
        for (var i = sources.Count - 1; i >= 0; i--)
        {
            var source = sources[i];
            if (!GraphicPlacement.IsGraphic(source) || !source.IsVisible)
                continue;
            if (x >= source.XPercent && x <= source.XPercent + source.WidthPercent &&
                y >= source.YPercent && y <= source.YPercent + source.HeightPercent)
                return source;
        }
        return null;
    }

    /// <summary>
    /// Nouvelle position après déplacement : aimantée aux bords et au centre, et toujours
    /// au moins en partie visible.
    /// </summary>
    public static (double X, double Y) Move(double x, double y, double width, double height) =>
        (Align(x, width), Align(y, height));

    /// <summary>
    /// L'élément est-il au milieu ? En largeur (sur l'axe vertical) et en hauteur (sur l'axe horizontal).
    /// </summary>
    public static (bool Horizontally, bool Vertically) AtCenter(double x, double y, double width, double height) =>
        (Math.Abs(x + width / 2 - 50) <= CenterTolerance, Math.Abs(y + height / 2 - 50) <= CenterTolerance);

    private static double Align(double position, double size)
    {
        if (Math.Abs(position) <= Snap)
            return 0;
        if (Math.Abs(position + size - 100) <= Snap)
            return 100 - size;
        if (Math.Abs(position + size / 2 - 50) <= Snap)
            return 50 - size / 2;
        return Math.Clamp(position, 5 - size, 95);
    }

    /// <summary>
    /// Nouvelle taille en tirant le coin bas-droit (coin haut-gauche fixe).
    /// <paramref name="keepRatio"/> conserve les proportions (images).
    /// </summary>
    public static (double Width, double Height) Resize(double startWidth, double startHeight, double width, double height, bool keepRatio)
    {
        if (keepRatio && startWidth > 0 && startHeight > 0)
        {
            // La plus grande des deux variations commande l'échelle.
            var byWidth = width / startWidth;
            var byHeight = height / startHeight;
            var scale = Math.Abs(byWidth - 1) >= Math.Abs(byHeight - 1) ? byWidth : byHeight;
            var smallest = Math.Max(MinWidth / startWidth, MinHeight / startHeight);
            var largest = Math.Min(200 / startWidth, 200 / startHeight);
            scale = Math.Clamp(scale, smallest, Math.Max(smallest, largest));
            return (startWidth * scale, startHeight * scale);
        }

        return (Math.Clamp(width, MinWidth, 200), Math.Clamp(height, MinHeight, 200));
    }
}
