using System.Diagnostics;

namespace EeccStudio.Core.Network;

/// <summary>
/// Prépare les images habillées en arrière-plan, jusqu'à deux à la fois. Les sorties (direct,
/// enregistrement, plateformes) reçoivent la dernière image prête sans attendre le dessin :
/// leur cadence ne dépend plus du temps de préparation d'une image.
/// </summary>
/// <remarks>La fonction d'habillage doit supporter deux appels simultanés.</remarks>
public sealed class OnAirFramePipeline
{
    private const int Workers = 2;

    /// <summary>
    /// Attente maximale d'une image presque prête : un habillage rapide part sans retard, et une
    /// sortie réglée sur la même cadence que la caméra ne répète pas l'image précédente.
    /// </summary>
    private const int PatienceMs = 10;

    /// <summary>Image fixe (caméra coupée, diapo) : elle est redessinée à 30 i/s pour les animations.</summary>
    private const int AnimationMs = 30;

    /// <summary>En dessous de cet âge, la caméra est considérée en mouvement : ses nouvelles images suffisent.</summary>
    private const int MovingMs = 50;

    /// <summary>Au-delà, l'image prête est périmée (plus aucune sortie ne demandait) : on attend la nouvelle.</summary>
    private const int StaleMs = 250;

    private readonly object _gate = new();
    private readonly Func<long> _clock;
    private byte[]? _ready;
    private long _readyOrder;
    private long _readyAt;
    private byte[]? _startedSource;
    private long _startedAt;
    private long _sourceSince;
    private long _order;
    private int _running;

    public OnAirFramePipeline(Func<long>? clock = null) => _clock = clock ?? Now;

    // Environment.TickCount64 avance par pas de 15 ms : trop grossier pour cadencer à 30 i/s.
    private static long Now() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    public byte[] Get(byte[] source, Func<byte[], byte[]?> decorate)
    {
        lock (_gate)
        {
            var now = _clock();
            var stale = _ready == null || now - _readyAt > StaleMs;
            var sameSource = ReferenceEquals(source, _startedSource);
            var wanted = !sameSource || now - _startedAt >= (now - _sourceSince > MovingMs ? AnimationMs : MovingMs);
            if (wanted && _running < Workers)
            {
                var order = ++_order;
                if (!sameSource)
                    _sourceSince = now;
                _startedSource = source;
                _startedAt = now;
                _running++;
                ThreadPool.QueueUserWorkItem(_ => Render(source, decorate, order));
            }

            if (stale)
            {
                var target = _order;
                while (_readyOrder < target)
                    Monitor.Wait(_gate);
            }
            else
            {
                // Plus récente que la dernière prête : la suivante dans l'ordre suffit.
                var seen = _readyOrder;
                var deadline = Now() + PatienceMs;
                for (var left = PatienceMs; _readyOrder == seen && seen < _order && left > 0; left = (int)(deadline - Now()))
                    Monitor.Wait(_gate, left);
            }

            return _ready ?? source;
        }
    }

    private void Render(byte[] source, Func<byte[], byte[]?> decorate, long order)
    {
        var frame = source;
        try
        {
            if (decorate(source) is { Length: > 3 } decorated)
                frame = decorated;
        }
        catch
        {
            // Un habillage défectueux ne doit jamais couper l'image du direct.
        }

        lock (_gate)
        {
            _running--;
            // Une image plus ancienne qui finit après une plus récente est abandonnée.
            if (order > _readyOrder)
            {
                _ready = frame;
                _readyOrder = order;
                _readyAt = _clock();
            }
            Monitor.PulseAll(_gate);
        }
    }
}
