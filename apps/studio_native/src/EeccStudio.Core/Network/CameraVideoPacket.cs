namespace EeccStudio.Core.Network;

/// <summary>Nature d'un paquet vidéo H.264 envoyé par EECC Caméra.</summary>
public enum CameraVideoKind : byte
{
    /// <summary>Paramètres du flux (SPS/PPS).</summary>
    H264Config = 1,

    /// <summary>Image clé (IDR), décodable seule ; le téléphone place les paramètres devant.</summary>
    H264KeyFrame = 2,

    /// <summary>Image intermédiaire, qui dépend des précédentes.</summary>
    H264DeltaFrame = 3,

    /// <summary>Son du micro : PCM 16 bits (<see cref="CameraAudioPayload"/>), même horloge que les images.</summary>
    AudioPcm = 4,
}

/// <summary>
/// Paquet vidéo binaire d'EECC Caméra : 12 octets d'en-tête puis des unités NAL H.264 Annex-B.
/// <list type="bullet">
/// <item>octets 0-1 : « EV » (0x45 0x56)</item>
/// <item>octet 2 : version du format (1)</item>
/// <item>octet 3 : nature (1 paramètres, 2 image clé, 3 image intermédiaire, 4 son PCM)</item>
/// <item>octets 4-11 : horodatage en microsecondes, gros-boutiste</item>
/// </list>
/// Une image JPEG commence toujours par 0xFF 0xD8 : un message sans la signature « EV »
/// reste traité comme avant, une image JPEG complète.
/// </summary>
public readonly struct CameraVideoPacket
{
    public const byte Magic0 = 0x45; // 'E'
    public const byte Magic1 = 0x56; // 'V'
    public const byte Version = 1;
    public const int HeaderLength = 12;

    public CameraVideoPacket(CameraVideoKind kind, long timestampUs, ReadOnlyMemory<byte> payload)
    {
        Kind = kind;
        TimestampUs = timestampUs;
        Payload = payload;
    }

    public CameraVideoKind Kind { get; }
    public long TimestampUs { get; }
    public ReadOnlyMemory<byte> Payload { get; }

    /// <summary>Le message porte la signature « EV » : ce n'est pas un JPEG, même si la version est inconnue.</summary>
    public static bool HasSignature(ReadOnlySpan<byte> data) =>
        data.Length >= 2 && data[0] == Magic0 && data[1] == Magic1;

    public static bool TryParse(byte[] data, out CameraVideoPacket packet)
    {
        packet = default;
        if (data == null || data.Length < HeaderLength || !HasSignature(data) || data[2] != Version)
            return false;
        var kind = (CameraVideoKind)data[3];
        if (kind is not (CameraVideoKind.H264Config or CameraVideoKind.H264KeyFrame or CameraVideoKind.H264DeltaFrame or CameraVideoKind.AudioPcm))
            return false;
        long timestamp = 0;
        for (var i = 4; i < HeaderLength; i++)
            timestamp = (timestamp << 8) | data[i];
        packet = new CameraVideoPacket(kind, timestamp, new ReadOnlyMemory<byte>(data, HeaderLength, data.Length - HeaderLength));
        return true;
    }

    public static byte[] Encode(CameraVideoKind kind, long timestampUs, ReadOnlySpan<byte> payload)
    {
        var data = new byte[HeaderLength + payload.Length];
        data[0] = Magic0;
        data[1] = Magic1;
        data[2] = Version;
        data[3] = (byte)kind;
        var value = (ulong)Math.Max(0, timestampUs);
        for (var i = HeaderLength - 1; i >= 4; i--)
        {
            data[i] = (byte)(value & 0xFF);
            value >>= 8;
        }
        payload.CopyTo(data.AsSpan(HeaderLength));
        return data;
    }
}

/// <summary>
/// Contenu d'un paquet son (<see cref="CameraVideoKind.AudioPcm"/>) : fréquence d'échantillonnage
/// (4 octets, gros-boutiste), nombre de voies (1 octet), puis échantillons PCM 16 bits petit-boutistes,
/// entrelacés si stéréo. Le téléphone envoie 48 kHz mono par blocs de 20 ms.
/// </summary>
public readonly struct CameraAudioPayload
{
    public const int HeaderLength = 5;

    /// <summary>Valeur de la négociation : téléphone <c>audio_codecs</c>, régie <c>audio_transport</c>.</summary>
    public const string Codec = "pcm_s16le";

    public CameraAudioPayload(int sampleRate, int channels, ReadOnlyMemory<byte> pcm)
    {
        SampleRate = sampleRate;
        Channels = channels;
        Pcm = pcm;
    }

    public int SampleRate { get; }
    public int Channels { get; }
    public ReadOnlyMemory<byte> Pcm { get; }

    public static bool TryParse(ReadOnlyMemory<byte> payload, out CameraAudioPayload audio)
    {
        audio = default;
        var span = payload.Span;
        if (span.Length < HeaderLength)
            return false;
        var rate = (span[0] << 24) | (span[1] << 16) | (span[2] << 8) | span[3];
        int channels = span[4];
        if (rate is < 8000 or > 96000 || channels is < 1 or > 2)
            return false;
        if ((span.Length - HeaderLength) % (2 * channels) != 0)
            return false;
        audio = new CameraAudioPayload(rate, channels, payload[HeaderLength..]);
        return true;
    }

    public static byte[] Encode(int sampleRate, int channels, ReadOnlySpan<byte> pcm)
    {
        var data = new byte[HeaderLength + pcm.Length];
        data[0] = (byte)(sampleRate >> 24);
        data[1] = (byte)(sampleRate >> 16);
        data[2] = (byte)(sampleRate >> 8);
        data[3] = (byte)sampleRate;
        data[4] = (byte)channels;
        pcm.CopyTo(data.AsSpan(HeaderLength));
        return data;
    }
}

/// <summary>Outils sur un flux H.264 Annex-B (unités NAL séparées par 00 00 01 ou 00 00 00 01).</summary>
public static class AnnexB
{
    public const int NalSlice = 1;
    public const int NalIdr = 5;
    public const int NalSei = 6;
    public const int NalSps = 7;
    public const int NalPps = 8;
    public const int NalAccessUnitDelimiter = 9;

    /// <summary>
    /// Délimiteur d'unité d'accès. Écrit après chaque image envoyée à ffmpeg : l'analyseur H.264
    /// sait alors tout de suite que l'image est complète, au lieu d'attendre la suivante (33 ms).
    /// </summary>
    public static ReadOnlySpan<byte> AccessUnitDelimiter => new byte[] { 0x00, 0x00, 0x00, 0x01, 0x09, 0xF0 };

    /// <summary>Types des unités NAL (5 bits de poids faible), dans l'ordre du flux.</summary>
    public static List<int> NalTypes(ReadOnlySpan<byte> data)
    {
        var types = new List<int>();
        var i = 0;
        while (i + 3 < data.Length)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                types.Add(data[i + 3] & 0x1F);
                i += 3;
            }
            else
            {
                i++;
            }
        }

        return types;
    }

    public static bool Contains(ReadOnlySpan<byte> data, int nalType) => NalTypes(data).Contains(nalType);
}
