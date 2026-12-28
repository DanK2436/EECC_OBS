namespace EeccStudio.Core.Network;

/// <summary>Ce que le décodeur doit faire d'un paquet reçu.</summary>
public readonly struct H264GateDecision
{
    private H264GateDecision(byte[]? data, bool needsKeyFrame, bool restartDecoder)
    {
        Data = data;
        NeedsKeyFrame = needsKeyFrame;
        RestartDecoder = restartDecoder;
    }

    /// <summary>Octets à écrire dans l'entrée de ffmpeg, ou <c>null</c> si le paquet est écarté.</summary>
    public byte[]? Data { get; }

    /// <summary>Demander une image clé au téléphone.</summary>
    public bool NeedsKeyFrame { get; }

    /// <summary>Les paramètres du flux ont changé (autre définition) : relancer ffmpeg.</summary>
    public bool RestartDecoder { get; }

    public static H264GateDecision Write(byte[] data) => new(data, false, false);
    public static H264GateDecision Drop(bool needsKeyFrame) => new(null, needsKeyFrame, false);
    public static H264GateDecision Restart() => new(null, true, true);
}

/// <summary>
/// Règles d'entrée du décodeur H.264 d'un téléphone, sans processus ni réseau (testables seules) :
/// <list type="bullet">
/// <item>rien n'entre avant une image clé accompagnée de ses paramètres SPS/PPS ;</item>
/// <item>une image clé sans paramètres reçoit les derniers paramètres reçus ;</item>
/// <item>après un retard, les images intermédiaires sont écartées jusqu'à la prochaine image clé ;</item>
/// <item>chaque image est suivie d'un délimiteur d'unité d'accès, pour être décodée sans attendre la suivante.</item>
/// </list>
/// </summary>
public sealed class H264StreamGate
{
    private byte[]? _config;
    private bool _decoderHasParameters;
    private bool _waitingForKeyFrame = true;

    /// <summary>Les images intermédiaires sont écartées jusqu'à la prochaine image clé.</summary>
    public bool WaitingForKeyFrame => _waitingForKeyFrame;

    /// <summary>Derniers paramètres SPS/PPS reçus du téléphone.</summary>
    public ReadOnlyMemory<byte> Config => _config;

    /// <summary>Nouveau processus ffmpeg : il ne connaît encore aucun paramètre.</summary>
    public void ResetDecoder()
    {
        _decoderHasParameters = false;
        _waitingForKeyFrame = true;
    }

    /// <summary>Retard accumulé : on saute jusqu'à la prochaine image clé.</summary>
    public void SkipToNextKeyFrame() => _waitingForKeyFrame = true;

    public H264GateDecision Accept(CameraVideoPacket packet)
    {
        var payload = packet.Payload.Span;
        if (payload.IsEmpty)
            return H264GateDecision.Drop(false);

        switch (packet.Kind)
        {
            case CameraVideoKind.H264Config:
            {
                var changed = _config != null && !payload.SequenceEqual(_config);
                _config = payload.ToArray();
                // Autre définition ou autre encodeur : le décodeur en cours ne doit pas continuer.
                return changed && _decoderHasParameters ? H264GateDecision.Restart() : H264GateDecision.Drop(false);
            }

            case CameraVideoKind.H264KeyFrame:
            {
                byte[] data;
                if (AnnexB.Contains(payload, AnnexB.NalSps))
                    data = payload.ToArray();
                else if (_config != null)
                    data = Concat(_config, payload);
                else if (_decoderHasParameters)
                    data = payload.ToArray();
                else
                    return H264GateDecision.Drop(needsKeyFrame: true); // indécodable sans SPS/PPS

                _decoderHasParameters = true;
                _waitingForKeyFrame = false;
                return H264GateDecision.Write(WithDelimiter(data));
            }

            case CameraVideoKind.H264DeltaFrame:
                if (_waitingForKeyFrame || !_decoderHasParameters)
                    return H264GateDecision.Drop(needsKeyFrame: true);
                return H264GateDecision.Write(WithDelimiter(payload));

            default:
                return H264GateDecision.Drop(false); // le son ne passe jamais par le décodeur vidéo
        }
    }

    private static byte[] Concat(byte[] first, ReadOnlySpan<byte> second)
    {
        var data = new byte[first.Length + second.Length];
        first.CopyTo(data, 0);
        second.CopyTo(data.AsSpan(first.Length));
        return data;
    }

    private static byte[] WithDelimiter(ReadOnlySpan<byte> frame)
    {
        var delimiter = AnnexB.AccessUnitDelimiter;
        var data = new byte[frame.Length + delimiter.Length];
        frame.CopyTo(data);
        delimiter.CopyTo(data.AsSpan(frame.Length));
        return data;
    }
}
