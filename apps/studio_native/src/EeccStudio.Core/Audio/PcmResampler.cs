namespace EeccStudio.Core.Audio;

/// <summary>
/// Convertit le son d'un téléphone (PCM 16 bits, mono ou stéréo, 8 à 96 kHz) au format du bus
/// de la régie : 44,1 kHz stéréo 16 bits (<see cref="ProgramAudioMix"/>).
/// Interpolation linéaire qui garde sa position d'un bloc à l'autre : pas de clic entre deux
/// blocs de 20 ms, et le nombre d'échantillons produits suit exactement la durée reçue.
/// </summary>
public sealed class PcmResampler
{
    public const int OutputRate = ProgramAudioMix.SampleRate;

    private int _inputRate;
    private double _position; // position du prochain échantillon de sortie, en échantillons d'entrée du bloc courant
    private bool _hasPrevious;
    private short _previousLeft;
    private short _previousRight;

    public void Reset()
    {
        _inputRate = 0;
        _position = 0;
        _hasPrevious = false;
    }

    /// <summary>Bloc PCM 16 bits petit-boutiste → échantillons stéréo entrelacés à 44,1 kHz.</summary>
    public short[] ToStereo44k(ReadOnlySpan<byte> pcm, int sampleRate, int channels)
    {
        if (sampleRate <= 0 || channels is < 1 or > 2)
            return Array.Empty<short>();
        var frames = pcm.Length / (2 * channels);
        if (frames == 0)
            return Array.Empty<short>();
        if (sampleRate != _inputRate)
        {
            Reset();
            _inputRate = sampleRate;
        }

        var left = new short[frames];
        var right = new short[frames];
        for (var i = 0; i < frames; i++)
        {
            var offset = i * 2 * channels;
            left[i] = (short)(pcm[offset] | (pcm[offset + 1] << 8));
            right[i] = channels == 2 ? (short)(pcm[offset + 2] | (pcm[offset + 3] << 8)) : left[i];
        }

        var step = (double)sampleRate / OutputRate;
        // Le bloc précédent fournit l'échantillon d'indice -1 pour interpoler la jonction.
        var position = _hasPrevious ? _position : 0.0;
        var capacity = (int)Math.Ceiling((frames + 1) / step) + 2;
        var output = new short[capacity * 2];
        var produced = 0;
        while (position <= frames - 1 && produced < capacity)
        {
            var index = (int)Math.Floor(position);
            var fraction = position - index;
            var l0 = index < 0 ? _previousLeft : left[index];
            var r0 = index < 0 ? _previousRight : right[index];
            var next = Math.Min(index + 1, frames - 1);
            var l1 = left[next];
            var r1 = right[next];
            output[produced * 2] = (short)Math.Round(l0 + ((l1 - l0) * fraction));
            output[(produced * 2) + 1] = (short)Math.Round(r0 + ((r1 - r0) * fraction));
            produced++;
            position += step;
        }

        _position = position - frames; // relatif au bloc suivant (entre -1 et 0)
        _previousLeft = left[frames - 1];
        _previousRight = right[frames - 1];
        _hasPrevious = true;
        return produced * 2 == output.Length ? output : output.AsSpan(0, produced * 2).ToArray();
    }

    /// <summary>Niveau d'un bloc pour un vumètre : 0 (-60 dBFS ou moins) à 1 (0 dBFS).</summary>
    public static double LevelOf(ReadOnlySpan<short> samples)
    {
        if (samples.IsEmpty)
            return 0;
        double sum = 0;
        foreach (var sample in samples)
            sum += sample * (double)sample;
        var rms = Math.Sqrt(sum / samples.Length) / 32768.0;
        if (rms <= 0)
            return 0;
        var db = 20.0 * Math.Log10(rms);
        return Math.Clamp((db + 60.0) / 60.0, 0, 1);
    }
}
