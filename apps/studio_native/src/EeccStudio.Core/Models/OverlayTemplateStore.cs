using System.Text.Json;
using System.Text.Json.Serialization;

namespace EeccStudio.Core.Models;

/// <summary>Habillage enregistré comme modèle réutilisable (texte, style, forme, animations, position).</summary>
public sealed class OverlayTemplate
{
    public string Name { get; set; } = "";
    public DateTime SavedAt { get; set; } = DateTime.Now;
    public StudioSource Source { get; set; } = new();

    public override string ToString() => Name;
}

/// <summary>
/// Modèles d'habillage de l'utilisateur, stockés dans %APPDATA%\EECC Studio\overlay_templates.json.
/// Ils sont donc disponibles dans toutes les scènes et toutes les collections.
/// </summary>
public static class OverlayTemplateStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EECC Studio", "overlay_templates.json");

    public static List<OverlayTemplate> Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path))
                return [];
            return JsonSerializer.Deserialize<List<OverlayTemplate>>(File.ReadAllText(path), Json) ?? [];
        }
        catch
        {
            // Fichier abîmé : on repart d'une liste vide plutôt que de bloquer la régie.
            return [];
        }
    }

    public static void Save(IEnumerable<OverlayTemplate> templates, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(templates.ToList(), Json));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Copie de l'habillage, prête à être enregistrée (sans état d'antenne).</summary>
    public static OverlayTemplate Capture(string name, StudioSource source)
    {
        var copy = source.Clone(newId: false);
        copy.Id = "";
        copy.IsVisible = true;
        copy.StopwatchStartedAt = null;
        return new OverlayTemplate { Name = name.Trim(), SavedAt = DateTime.Now, Source = copy };
    }

    /// <summary>Nouvel habillage créé à partir d'un modèle.</summary>
    public static StudioSource Instantiate(OverlayTemplate template)
    {
        var source = template.Source.Clone(newId: true);
        source.GraphicPlaced = true;
        source.IsVisible = true;
        source.StopwatchStartedAt = null;
        return source;
    }
}
