using System.Diagnostics;

namespace EeccStudio.Core.Audio;

/// <summary>
/// Bus master stéréo 16 bits. Les pistes soumises sont sommées selon leur volume et leur sourdine.
/// <para>
/// Le mélange avance sur une seule horloge, au rythme réel : un appel ne mélange que le son du temps
/// écoulé depuis le mélange précédent. Plusieurs sorties (direct EECC TV, enregistrement, YouTube…)
/// peuvent donc lire en même temps sans vider les pistes plus vite que le temps réel.
/// </para>
/// <para>
/// Chaque lecteur (un fil : chaque sortie a le sien) garde sa propre position dans l'anneau et reçoit
/// tout le son : une lecture ne retire rien aux autres.
/// </para>
/// </summary>
public sealed class ProgramAudioMix
{
    public const int SampleRate = 44100;
    public const int Channels = 2;

    /// <summary>Après une longue pause, au plus 1 s est mélangée d'un coup : le reste du temps est sauté.</summary>
    private const int MaxCatchUpFrames = SampleRate;

    /// <summary>Une piste qui a reçu du son il y a moins de 250 ms est « en cours » : un lecteur en avance l'attend.</summary>
    private static readonly long LiveWindowTicks = Stopwatch.Frequency / 4;

    /// <summary>Un lecteur qui n'a rien lu depuis plus d'une seconde repart du son le plus récent.</summary>
    private static readonly long StaleReaderTicks = Stopwatch.Frequency;

    /// <summary>Marge d'attente d'un lecteur en avance, en plus de la durée du son qui lui manque.</summary>
    private static readonly long WaitMarginTicks = Stopwatch.Frequency / 10;

    private readonly object _gate = new();
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);

    // 2 s de son déjà mélangé : une sortie en retard (disque lent, pause du programme) ne perd rien.
    private readonly short[] _ring = new short[SampleRate * Channels * 2];
    private int _ringWrite;
    private long _samplesWritten;

    // Horloge du mélange : démarre à la première lecture ; le temps sauté après une longue pause est compté à part.
    private long _clockStart = -1;
    private long _framesSkipped;
    private readonly int _identity = Random.Shared.Next(1, int.MaxValue);

    // Position de lecture du fil appelant (une sortie = un fil).
    [ThreadStatic]
    private static int _readerMix;

    [ThreadStatic]
    private static long _readerPos;

    [ThreadStatic]
    private static long _readerLastRead;

    public double MasterLevelDb { get; private set; } = -60;

    public void SetGain(string id, float volume)
    {
        lock (_gate)
            TrackFor(id).Volume = Math.Clamp(volume, 0f, 1f);
    }

    public void SetMute(string id, bool mute)
    {
        lock (_gate)
            TrackFor(id).Mute = mute;
    }

    public void SetBalance(string id, float balance)
    {
        lock (_gate)
            TrackFor(id).Balance = Math.Clamp(balance, -1f, 1f);
    }

    /// <summary>Faux pour « écoute seule » : la piste reste visible au vumètre, absente du programme.</summary>
    public void SetRouteToMaster(string id, bool send)
    {
        lock (_gate)
            TrackFor(id).SendToMaster = send;
    }

    /// <summary>
    /// Retard maximal d'une piste en attente de mixage. Au-delà, les plus anciens échantillons sont
    /// jetés : une source en direct (téléphone) ne prend pas des secondes de retard sur l'image
    /// quand personne ne lit le bus. Par défaut : 2 secondes.
    /// </summary>
    public void SetMaxPending(string id, int frames)
    {
        lock (_gate)
            TrackFor(id).MaxPendingSamples = Math.Clamp(frames, SampleRate / 100, SampleRate * 2) * Channels;
    }

    public IReadOnlyDictionary<string, double> CopyLevels()
    {
        lock (_gate)
        {
            var levels = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var pair in _tracks)
                levels[pair.Key] = pair.Value.LevelDb;
            levels["master"] = MasterLevelDb;
            return levels;
        }
    }

    public void Submit(string id, ReadOnlySpan<short> interleavedStereo)
    {
        if (interleavedStereo.Length == 0)
            return;
        lock (_gate)
        {
            var track = TrackFor(id);
            track.LastSubmit = Stopwatch.GetTimestamp();
            var queue = track.Pending;
            for (var i = 0; i < interleavedStereo.Length; i++)
                queue.Enqueue(interleavedStereo[i]);
            var cap = track.MaxPendingSamples;
            // Par paires gauche/droite, pour ne jamais inverser les voies.
            while (queue.Count > cap && queue.Count >= 2)
            {
                queue.Dequeue();
                queue.Dequeue();
            }
        }
    }

    /// <summary>
    /// Lit <paramref name="frames"/> images stéréo pour la sortie du fil appelant.
    /// Le mélange rattrape d'abord l'horloge. Une sortie en avance sur l'horloge attend le son qui
    /// lui manque tant qu'une piste reçoit du son (au plus la durée de ce son, plus une marge) :
    /// elle est ainsi tenue au rythme réel. Si aucune piste ne reçoit de son, le manque reste en silence.
    /// </summary>
    public byte[] Render(int frames)
    {
        if (frames < 1)
            frames = 1;
        var need = frames * Channels;
        var bytes = new byte[need * 2];
        var copied = 0;
        var placed = false;
        long deadline = 0;
        while (true)
        {
            int missing;
            lock (_gate)
            {
                var now = Stopwatch.GetTimestamp();
                AdvanceClock(now);
                if (!placed)
                {
                    PlaceReader(need, now);
                    placed = true;
                }

                copied += Read(bytes, copied, need - copied);
                missing = need - copied;
                if (missing == 0 || !IsLive(now) || (deadline != 0 && now >= deadline))
                {
                    _readerLastRead = now;
                    return bytes;
                }

                if (deadline == 0)
                    deadline = now + FramesToTicks(missing / Channels) + WaitMarginTicks;
            }

            // Hors du verrou : les sources et les autres sorties continuent pendant l'attente.
            var waitMs = (int)((missing / Channels * 1000L) / SampleRate);
            Thread.Sleep(Math.Clamp(waitMs, 1, 20));
        }
    }

    /// <summary>Mélange le son du temps écoulé depuis le dernier mélange (au plus <see cref="MaxCatchUpFrames"/>).</summary>
    private void AdvanceClock(long now)
    {
        if (_clockStart < 0)
        {
            _clockStart = now;
            return;
        }

        var due = TicksToFrames(now - _clockStart) - _framesSkipped - (_samplesWritten / Channels);
        if (due <= 0)
            return;
        if (due > MaxCatchUpFrames)
        {
            _framesSkipped += due - MaxCatchUpFrames;
            due = MaxCatchUpFrames;
        }

        Commit((int)due);
    }

    /// <summary>
    /// Une nouvelle sortie (ou une sortie arrêtée plus d'une seconde, ou trop en retard) commence par
    /// le son le plus récent. Les autres reprennent exactement là où elles s'étaient arrêtées.
    /// </summary>
    private void PlaceReader(int need, long now)
    {
        var fresh = _readerMix != _identity
            || _readerPos > _samplesWritten
            || _samplesWritten - _readerPos > _ring.Length
            || now - _readerLastRead > StaleReaderTicks;
        if (!fresh)
            return;
        _readerMix = _identity;
        // Jamais avant le plus ancien son encore présent dans l'anneau.
        var oldest = Math.Max(0, _samplesWritten - _ring.Length);
        _readerPos = Math.Max(oldest, _samplesWritten - need);
    }

    /// <summary>Vrai si une piste a du son en attente ou en a reçu il y a peu.</summary>
    private bool IsLive(long now)
    {
        foreach (var pair in _tracks)
        {
            if (pair.Key == "master")
                continue;
            var track = pair.Value;
            if (track.Pending.Count > 0)
                return true;
            if (track.LastSubmit != 0 && now - track.LastSubmit < LiveWindowTicks)
                return true;
        }

        return false;
    }

    /// <summary>Mélange exactement <paramref name="frames"/> images dans l'anneau (silence pour les pistes vides).</summary>
    private void Commit(int frames)
    {
        var count = frames * Channels;
        Track? master = null;
        var sources = new List<Track>(_tracks.Count);
        foreach (var pair in _tracks)
        {
            if (pair.Key == "master")
                master = pair.Value;
            else
                sources.Add(pair.Value);
        }

        var masterVolume = master?.Volume ?? 1f;
        var masterMute = master?.Mute ?? false;
        double sumSq = 0;
        for (var i = 0; i < count; i++)
        {
            var left = i % 2 == 0;
            var mixed = 0;
            foreach (var track in sources)
            {
                if (track.Pending.Count == 0)
                    continue;
                var sample = track.Pending.Dequeue();
                track.LevelSum += sample * (double)sample;
                track.LevelCount++;
                if (track.Mute || !track.SendToMaster)
                    continue;
                var pan = PanGain(track.Balance, left);
                mixed += (int)(sample * track.Volume * pan);
            }

            if (masterMute)
                mixed = 0;
            else
                mixed = (int)(mixed * masterVolume);
            if (mixed > short.MaxValue)
                mixed = short.MaxValue;
            if (mixed < short.MinValue)
                mixed = short.MinValue;
            _ring[_ringWrite] = (short)mixed;
            if (++_ringWrite == _ring.Length)
                _ringWrite = 0;
            sumSq += mixed * (double)mixed;
        }

        _samplesWritten += count;
        MasterLevelDb = sumSq <= 0
            ? -60
            : Math.Max(-60, 20.0 * Math.Log10(Math.Sqrt(sumSq / count) / 32768.0));

        // Une piste muette retombe de 6 dB par 100 ms de son mélangé.
        var decayDb = 6.0 * frames / (SampleRate / 10.0);
        foreach (var pair in _tracks)
        {
            var track = pair.Value;
            if (track.LevelCount == 0)
            {
                track.LevelDb = Math.Max(-60, track.LevelDb - decayDb);
                continue;
            }

            var mean = track.LevelSum / track.LevelCount;
            track.LevelDb = mean <= 0
                ? -60
                : Math.Max(-60, 20.0 * Math.Log10(Math.Sqrt(mean) / 32768.0));
            track.LevelSum = 0;
            track.LevelCount = 0;
        }
    }

    private static float PanGain(float balance, bool left)
    {
        if (balance > -0.001f && balance < 0.001f)
            return 1f;
        return left
            ? (balance <= 0 ? 1f : 1f - balance)
            : (balance >= 0 ? 1f : 1f + balance);
    }

    /// <summary>Copie dans <paramref name="bytes"/> le son déjà mélangé à partir de la position du lecteur.</summary>
    private int Read(byte[] bytes, int offset, int count)
    {
        var available = _samplesWritten - _readerPos;
        var take = (int)Math.Min(count, Math.Max(0, available));
        var index = (int)(_readerPos % _ring.Length);
        for (var i = 0; i < take; i++)
        {
            var sample = _ring[index];
            var at = (offset + i) * 2;
            bytes[at] = (byte)sample;
            bytes[at + 1] = (byte)(sample >> 8);
            if (++index == _ring.Length)
                index = 0;
        }

        _readerPos += take;
        return take;
    }

    private static long TicksToFrames(long ticks)
    {
        var frequency = Stopwatch.Frequency;
        return (ticks / frequency * SampleRate) + (ticks % frequency * SampleRate / frequency);
    }

    private static long FramesToTicks(long frames) => frames * Stopwatch.Frequency / SampleRate;

    private Track TrackFor(string id)
    {
        if (!_tracks.TryGetValue(id, out var track))
        {
            track = new Track();
            _tracks[id] = track;
        }

        return track;
    }

    private sealed class Track
    {
        public float Volume = 1f;
        public float Balance;
        public bool Mute;
        public bool SendToMaster = true;
        public int MaxPendingSamples = SampleRate * Channels * 2;
        public long LastSubmit;
        public double LevelDb = -60;
        public double LevelSum;
        public int LevelCount;
        public Queue<short> Pending { get; } = new();
    }
}
