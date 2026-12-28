using System.Collections.Concurrent;
using EeccStudio.Core.Network;

namespace EeccStudio.Core.Audio;

/// <summary>
/// Verse le son de chaque téléphone dans sa piste du mélangeur (« Audio Caméra Mobile N »,
/// identifiant <c>mobile_cam_N</c>). De là il suit le chemin de toutes les pistes : chaîne DSP,
/// vumètre, enregistrement multipiste, bus programme (direct EECC TV, enregistrement, plateformes).
/// Le retard d'une piste de téléphone est plafonné à <see cref="MaxLatencyMs"/> pour rester
/// calé sur l'image.
/// </summary>
public sealed class CameraAudioRouter : IDisposable
{
    public const int MaxLatencyMs = 250;

    private readonly CameraServer _server;
    private readonly AudioEngine _engine;
    private readonly ConcurrentDictionary<string, string> _channels = new(StringComparer.OrdinalIgnoreCase);

    public CameraAudioRouter(CameraServer server, AudioEngine engine)
    {
        _server = server;
        _engine = engine;
        _server.OnCameraAudioReceived += OnCameraAudio;
    }

    /// <summary>« Cam-3 » → « mobile_cam_3 », la piste déjà prévue pour le premier téléphone s'appelle mobile_cam_1.</summary>
    public static string ChannelIdFor(string slot)
    {
        if (slot.StartsWith("Cam-", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(slot.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return $"mobile_cam_{number}";
        }

        return "mobile_" + slot.Trim().ToLowerInvariant();
    }

    public static string ChannelNameFor(string slot)
    {
        var id = ChannelIdFor(slot);
        return id.StartsWith("mobile_cam_", StringComparison.Ordinal)
            ? $"Audio Caméra Mobile {id["mobile_cam_".Length..]}"
            : $"Audio {slot}";
    }

    private void OnCameraAudio(string slot, short[] stereo)
    {
        var channelId = _channels.GetOrAdd(slot, key =>
        {
            var id = ChannelIdFor(key);
            _engine.AddChannel(id, ChannelNameFor(key));
            _engine.SetMaxLatency(id, MaxLatencyMs);
            return id;
        });
        _engine.SubmitPcm(channelId, stereo);
    }

    public void Dispose() => _server.OnCameraAudioReceived -= OnCameraAudio;
}
