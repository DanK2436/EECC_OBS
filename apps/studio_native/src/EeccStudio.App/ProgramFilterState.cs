using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EeccStudio.Core.Graphics;

namespace EeccStudio;

/// <summary>Filtre de la sortie programme, partagé par le direct, l'enregistrement et le moniteur.</summary>
public static class ProgramFilterState
{
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EECC_Studio", "filtre_programme.json");

    private sealed record Saved(string Id, double Intensity);

    private static volatile ProgramFilterKernel? _kernel;

    public static ProgramFilter? Current { get; private set; }

    /// <summary>Dosage de 0 à 1.</summary>
    public static double Intensity { get; private set; } = 1;

    /// <summary>Nul quand aucun filtre ne modifie l'image.</summary>
    public static ProgramFilterKernel? Kernel => _kernel;

    public static event Action? Changed;

    public static string Label => Current == null
        ? "Filtre : aucun"
        : $"Filtre : {Current.Name}" + (Intensity < 0.995 ? $" · {Intensity * 100:0} %" : "");

    public static void Set(string? id, double intensity)
    {
        Use(id, intensity);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Saved(Current?.Id ?? "", Intensity)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            App.WriteLog("Filtre non enregistré : " + error.Message);
        }
        Changed?.Invoke();
    }

    /// <summary>Reprend le filtre du dernier lancement.</summary>
    public static void Load()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return;
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(SettingsPath));
            if (saved != null)
                Use(saved.Id, saved.Intensity);
            Changed?.Invoke();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            App.WriteLog("Filtre non relu : " + error.Message);
        }
    }

    private static void Use(string? id, double intensity)
    {
        Current = ProgramFilterCatalog.Find(id);
        Intensity = Math.Clamp(intensity, 0, 1);
        var kernel = Current == null ? null : new ProgramFilterKernel(Current.Look.Blend(Intensity));
        _kernel = kernel is { IsIdentity: false } ? kernel : null;
    }

    /// <summary>Image filtrée pour l'écran, réduite à <paramref name="maxWidth"/> pixels de large.</summary>
    public static BitmapSource Render(BitmapSource source, ProgramFilterKernel? kernel, int maxWidth = 960)
    {
        if (kernel == null)
            return source;
        var input = source;
        if (input.PixelWidth > maxWidth)
        {
            var scale = maxWidth / (double)input.PixelWidth;
            input = new TransformedBitmap(input, new ScaleTransform(scale, scale));
        }
        if (input.Format != PixelFormats.Bgra32)
            input = new FormatConvertedBitmap(input, PixelFormats.Bgra32, null, 0);

        var width = input.PixelWidth;
        var height = input.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        input.CopyPixels(pixels, stride, 0);
        kernel.Apply(pixels, width, height, stride, 4);
        var output = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        output.Freeze();
        return output;
    }
}
