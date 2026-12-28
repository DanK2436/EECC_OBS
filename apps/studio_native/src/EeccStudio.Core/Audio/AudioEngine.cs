using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace EeccStudio.Core.Audio
{
    public class AudioChannel
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public float VolumeLinear { get; set; } = 1.0f; // 0.0 à 1.0
        public bool IsMuted { get; set; }
        public float CurrentLevelDb { get; set; } = -60.0f; // -inf à 0 dB
        public float PeakLevelDb { get; set; } = -60.0f;
        public float Balance { get; set; }
        public bool Locked { get; set; }
        public AudioMonitorMode Monitor { get; set; } = AudioMonitorMode.Off;
    }

    public enum AudioMonitorMode
    {
        Off,
        MonitorOnly,
        Both,
    }

    /// <summary>
    /// Moteur Audio Broadcast WASAPI / Multi-Pistes 32-bit float :
    /// - Chaîne DSP par canal (Coupe-bas 80 Hz, Noise Gate, Compresseur, Limiteur -1 dBFS, Lipsync Delay)
    /// - Mesure de sonie normalisée EBU R128 / LUFS
    /// - Enregistrement multipiste ISO indépendant WAV
    /// - Mixage master temps réel pour le streaming
    /// </summary>
    public class AudioEngine
    {
        private readonly List<AudioChannel> _channels = new();
        private readonly ProgramAudioMix _mix = new();
        private readonly ConcurrentDictionary<string, DspChain> _dspChains = new();
        private readonly LufsMeter _lufsMeter = new();
        private readonly IsoAudioRecorder _isoRecorder = new();
        private readonly object _lock = new();

        public LufsMeter LufsMeter => _lufsMeter;
        public IsoAudioRecorder IsoRecorder => _isoRecorder;

        public IReadOnlyList<AudioChannel> Channels
        {
            get
            {
                lock (_lock) return _channels.ToArray();
            }
        }

        public AudioEngine()
        {
            // Initialisation des canaux audio broadcast standard pour le culte
            AddChannel("master", "Programme Général (Master)");
            AddChannel("pastor_mic", "Micro Pupitre / Prédicateur");
            AddChannel("choir_music", "Chœur & Orchestre (Stéréo)");
            AddChannel("mobile_cam_1", "Audio Caméra Mobile 1");
            AddChannel("media_playback", "Vidéos & Diaporamas");
        }

        /// <summary>Une piste a été ajoutée (par exemple le son d'un téléphone qui vient de se relier).</summary>
        public event Action<AudioChannel>? ChannelAdded;

        public void AddChannel(string id, string name)
        {
            AudioChannel channel;
            lock (_lock)
            {
                if (_channels.Any(c => c.Id == id)) return;
                channel = new AudioChannel
                {
                    Id = id,
                    Name = name,
                    VolumeLinear = id == "master" ? 0.65f : 0.85f,
                    CurrentLevelDb = -60.0f,
                    PeakLevelDb = -60.0f
                };
                _channels.Add(channel);
                _mix.SetGain(id, id == "master" ? 0.65f : 0.85f);
            }

            ChannelAdded?.Invoke(channel);
        }

        /// <summary>Retard maximal d'une piste en direct (au-delà, le son le plus ancien est jeté).</summary>
        public void SetMaxLatency(string channelId, int milliseconds)
        {
            _mix.SetMaxPending(channelId, (int)((long)Math.Clamp(milliseconds, 10, 2000) * ProgramAudioMix.SampleRate / 1000));
        }

        public DspChain GetOrCreateDsp(string channelId)
        {
            return _dspChains.GetOrAdd(channelId, _ => new DspChain());
        }

        public bool RemoveChannel(string id)
        {
            if (string.Equals(id, "master", StringComparison.OrdinalIgnoreCase))
                return false;
            lock (_lock)
            {
                var idx = _channels.FindIndex(c => c.Id == id);
                if (idx < 0) return false;
                _channels.RemoveAt(idx);
                _dspChains.TryRemove(id, out _);
                return true;
            }
        }

        public void SetChannelDelay(string channelId, int delayMs)
        {
            var dsp = GetOrCreateDsp(channelId);
            dsp.DelayMs = Math.Clamp(delayMs, 0, 1000);
        }

        public void SetVolume(string channelId, float volumeLinear)
        {
            var volume = Math.Clamp(volumeLinear, 0.0f, 1.0f);
            _mix.SetGain(channelId, volume);
            lock (_lock)
            {
                var ch = _channels.Find(c => c.Id == channelId);
                if (ch != null)
                    ch.VolumeLinear = volume;
            }
        }

        public void SetMute(string channelId, bool isMuted)
        {
            _mix.SetMute(channelId, isMuted);
            lock (_lock)
            {
                var ch = _channels.Find(c => c.Id == channelId);
                if (ch != null)
                    ch.IsMuted = isMuted;
            }
        }

        public void SetBalance(string channelId, float balance)
        {
            var pan = Math.Clamp(balance, -1f, 1f);
            _mix.SetBalance(channelId, pan);
            lock (_lock)
            {
                var ch = _channels.Find(c => c.Id == channelId);
                if (ch != null)
                    ch.Balance = pan;
            }
        }

        public void SetMonitor(string channelId, AudioMonitorMode mode)
        {
            _mix.SetRouteToMaster(channelId, mode != AudioMonitorMode.MonitorOnly);
            lock (_lock)
            {
                var ch = _channels.Find(c => c.Id == channelId);
                if (ch != null)
                    ch.Monitor = mode;
            }
        }

        public void PublishLevels()
        {
            var levels = _mix.CopyLevels();
            lock (_lock)
            {
                foreach (var channel in _channels)
                {
                    if (!levels.TryGetValue(channel.Id, out var db))
                        continue;
                    channel.CurrentLevelDb = (float)db;
                    if (db > channel.PeakLevelDb)
                        channel.PeakLevelDb = (float)db;
                }
            }
        }

        /// <summary>
        /// Ajoute des échantillons stéréo entrelacés sur une piste du bus en appliquant la chaîne DSP
        /// et l'enregistrement ISO indépendant.
        /// </summary>
        public void SubmitPcm(string channelId, ReadOnlySpan<short> interleavedStereo)
        {
            if (interleavedStereo.Length == 0) return;

            // 1. Chaîne de traitement DSP par canal (Noise Gate, Coupe-bas, Compresseur, Lipsync)
            var dsp = GetOrCreateDsp(channelId);
            short[] processed = interleavedStereo.ToArray();
            dsp.Process(processed);

            // 2. Enregistrement multipiste ISO
            _isoRecorder.SubmitIsoTrack(channelId, processed);

            // 3. Soumission au mixeur master
            _mix.Submit(channelId, processed);
        }

        /// <summary>
        /// Lit le bus master pour une destination (une sortie = un fil). Le mélange avance au rythme réel,
        /// une seule fois pour toutes les sorties : chacune reçoit tout le son. Une sortie en avance sur
        /// l'horloge attend le son qui lui manque (au plus sa durée) tant qu'une piste reçoit du son.
        /// </summary>
        public byte[] RenderMaster(int frames)
        {
            var bytes = _mix.Render(frames);

            if (bytes.Length >= 4)
            {
                short[] samples = new short[bytes.Length / 2];
                Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
                _lufsMeter.ProcessSamples(samples);
            }

            lock (_lock)
            {
                var master = _channels.Find(channel => channel.Id == "master");
                if (master != null)
                {
                    var db = (float)_mix.MasterLevelDb;
                    master.CurrentLevelDb = db;
                    if (db > master.PeakLevelDb)
                        master.PeakLevelDb = db;
                }
            }

            PublishLevels();
            return bytes;
        }
    }
}
