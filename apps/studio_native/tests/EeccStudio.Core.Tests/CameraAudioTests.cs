using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using EeccStudio.Core.Audio;
using EeccStudio.Core.Network;
using Xunit;

namespace EeccStudio.Core.Tests;

/// <summary>
/// Son du micro d'EECC Caméra : format des paquets, conversion au format du bus (44,1 kHz stéréo),
/// retard plafonné des pistes en direct et chemin complet téléphone → piste du mélangeur.
/// Le son est synthétique : ce n'est pas le micro d'un téléphone.
/// </summary>
public class CameraAudioTests
{
    // Vecteur partagé avec apps/camera_mobile/test/video_packet_test.dart (groupe AudioPayload).
    private static readonly byte[] AudioVector =
    {
        0x45, 0x56, 0x01, 0x04, 0x00, 0x00, 0x00, 0x00, 0x00, 0x0F, 0x42, 0x40,
        0x00, 0x00, 0xBB, 0x80, 0x01,
        0x00, 0x00, 0xFF, 0x7F, 0x01, 0x80, 0xFF, 0xFF,
    };

    private static readonly byte[] VectorPcm = { 0x00, 0x00, 0xFF, 0x7F, 0x01, 0x80, 0xFF, 0xFF };

    [Fact]
    public void Audio_SharedVector_MatchesThePhoneFormat()
    {
        var payload = CameraAudioPayload.Encode(48000, 1, VectorPcm);
        Assert.Equal(AudioVector, CameraVideoPacket.Encode(CameraVideoKind.AudioPcm, 1_000_000, payload));

        Assert.True(CameraVideoPacket.TryParse(AudioVector, out var packet));
        Assert.Equal(CameraVideoKind.AudioPcm, packet.Kind);
        Assert.Equal(1_000_000, packet.TimestampUs);
        Assert.True(CameraAudioPayload.TryParse(packet.Payload, out var audio));
        Assert.Equal(48000, audio.SampleRate);
        Assert.Equal(1, audio.Channels);
        Assert.Equal(VectorPcm, audio.Pcm.ToArray());
    }

    [Fact]
    public void AudioPayload_RejectsInconsistentContent()
    {
        Assert.False(CameraAudioPayload.TryParse(new byte[] { 0, 0, 0xBB }, out _));
        Assert.False(CameraAudioPayload.TryParse(CameraAudioPayload.Encode(48000, 1, new byte[7]), out _));
        Assert.False(CameraAudioPayload.TryParse(CameraAudioPayload.Encode(48000, 3, new byte[6]), out _));
        Assert.False(CameraAudioPayload.TryParse(CameraAudioPayload.Encode(1000, 1, new byte[2]), out _));
        Assert.True(CameraAudioPayload.TryParse(CameraAudioPayload.Encode(44100, 2, new byte[4]), out var stereo));
        Assert.Equal(2, stereo.Channels);
    }

    [Fact]
    public void Gate_NeverFeedsAudioToTheVideoDecoder()
    {
        var gate = new H264StreamGate();
        var decision = gate.Accept(new CameraVideoPacket(CameraVideoKind.AudioPcm, 0, CameraAudioPayload.Encode(48000, 1, new byte[4])));
        Assert.Null(decision.Data);
        Assert.False(decision.NeedsKeyFrame);
    }

    [Fact]
    public void Resampler_48kMono_Gives44kStereo_WithoutClicksBetweenChunks()
    {
        const int seconds = 2;
        var tone = Sine(48000, 1000, seconds, amplitude: 12000);

        // Tout d'un bloc.
        var whole = new PcmResampler().ToStereo44k(ToBytes(tone), 48000, 1);

        // Par blocs de 20 ms, comme le téléphone.
        var chunked = new List<short>();
        var resampler = new PcmResampler();
        for (var offset = 0; offset < tone.Length; offset += 960)
        {
            var chunk = tone.AsSpan(offset, Math.Min(960, tone.Length - offset)).ToArray();
            chunked.AddRange(resampler.ToStereo44k(ToBytes(chunk), 48000, 1));
        }

        // La durée est respectée : 44 100 images stéréo par seconde (à une près).
        Assert.InRange(whole.Length / 2, 44100 * seconds - 2, 44100 * seconds + 2);
        Assert.InRange(chunked.Count / 2, 44100 * seconds - 2, 44100 * seconds + 2);

        // Mono → les deux voies identiques.
        for (var i = 0; i < chunked.Count; i += 2)
            Assert.Equal(chunked[i], chunked[i + 1]);

        // Découpé ou non, le résultat est le même : pas de clic aux jonctions des blocs.
        var common = Math.Min(whole.Length, chunked.Count);
        for (var i = 0; i < common; i++)
            Assert.InRange(chunked[i] - whole[i], -1, 1);

        // La fréquence est conservée : 1 000 Hz → environ 2 000 passages par zéro par seconde.
        var crossings = 0;
        for (var i = 2; i < chunked.Count; i += 2)
        {
            if ((chunked[i - 2] < 0) != (chunked[i] < 0))
                crossings++;
        }

        Assert.InRange(crossings, 2000 * seconds - 10, 2000 * seconds + 10);
    }

    [Fact]
    public void Resampler_KeepsStereoChannelsApart()
    {
        // Gauche +1000, droite -1000, à 44,1 kHz : passage direct.
        var pcm = new byte[441 * 4];
        for (var i = 0; i < 441; i++)
        {
            BitConverter.TryWriteBytes(pcm.AsSpan(i * 4), (short)1000);
            BitConverter.TryWriteBytes(pcm.AsSpan((i * 4) + 2), (short)-1000);
        }

        var output = new PcmResampler().ToStereo44k(pcm, 44100, 2);
        Assert.Equal(441 * 2, output.Length);
        Assert.All(Enumerable.Range(0, 441), i =>
        {
            Assert.Equal(1000, output[i * 2]);
            Assert.Equal(-1000, output[(i * 2) + 1]);
        });
    }

    [Fact]
    public void Level_FollowsTheSignal()
    {
        Assert.Equal(0, PcmResampler.LevelOf(new short[480]));
        var loud = PcmResampler.LevelOf(Sine(44100, 440, 0.1, amplitude: 30000));
        var quiet = PcmResampler.LevelOf(Sine(44100, 440, 0.1, amplitude: 300));
        Assert.InRange(loud, 0.9, 1.0);
        Assert.InRange(quiet, 0.2, 0.5);
    }

    [Fact]
    public void LiveTrack_DoesNotAccumulateSecondsOfDelay()
    {
        var engine = new AudioEngine();
        engine.AddChannel("mobile_cam_2", "Audio Caméra Mobile 2");
        engine.SetMaxLatency("mobile_cam_2", 250);
        // 3 s de son arrivent alors que personne ne lit le bus (régie hors direct).
        // Une sinusoïde à 1 kHz : un signal continu serait effacé par le coupe-bas de la chaîne DSP.
        var second = StereoTone(Sine(ProgramAudioMix.SampleRate, 1000, 1.0, amplitude: 8000));
        for (var i = 0; i < 3; i++)
            engine.SubmitPcm("mobile_cam_2", second);

        // Seuls les 250 derniers millisecondes restent : au-delà, le bus est muet.
        var available = CountNonSilentFrames(engine.RenderMaster(ProgramAudioMix.SampleRate));
        Assert.InRange(available, (ProgramAudioMix.SampleRate / 4) - 50, (ProgramAudioMix.SampleRate / 4) + 1);
    }

    [Fact]
    public async Task PhoneAudio_ReachesItsMixerTrack_AndTheProgram()
    {
        using var server = new CameraServer(0) { VideoDecoderFactory = null };
        Assert.True(server.TryStart(out var detail), detail);
        var engine = new AudioEngine();
        using var router = new CameraAudioRouter(server, engine);
        var added = new ConcurrentQueue<string>();
        engine.ChannelAdded += channel => added.Enqueue(channel.Id);
        var received = new ConcurrentQueue<short[]>();
        server.OnCameraAudioReceived += (_, samples) => received.Enqueue(samples);

        // Deux téléphones : le premier a sa piste dès le démarrage, le second la reçoit à son premier son.
        using var first = await PairAsync(server, "Pupitre", withAudio: true);
        using var second = await PairAsync(server, "Chœur", withAudio: true);
        Assert.Equal("pcm_s16le", first.Ack.GetProperty("audio_transport").GetString());
        Assert.Equal("pcm_s16le", server.ConnectedCameras["Cam-1"].AudioTransport);

        var tone = Sine(48000, 440, 0.02, amplitude: 16000); // 20 ms
        for (var block = 0; block < 10; block++)
        {
            var packet = CameraVideoPacket.Encode(
                CameraVideoKind.AudioPcm,
                block * 20_000L,
                CameraAudioPayload.Encode(48000, 1, ToBytes(tone)));
            await first.Socket.SendAsync(packet, WebSocketMessageType.Binary, true, CancellationToken.None);
        }

        await SendAudioBlock(second.Socket, 0, tone);
        await WaitUntilAsync(() => received.Count >= 11);

        // 20 ms à 48 kHz → 882 images à 44,1 kHz (à une près), en stéréo.
        Assert.All(received, samples => Assert.InRange(samples.Length / 2, 881, 883));
        Assert.Equal(10, server.ConnectedCameras["Cam-1"].AudioPacketsReceived);
        Assert.True(server.ConnectedCameras["Cam-1"].AudioLevel > 0.5);
        Assert.Null(server.GetCameraFrame("Cam-1"));

        // Pistes : mobile_cam_1 existait, mobile_cam_2 apparaît (sa tranche s'ajoute dans la régie).
        Assert.Contains(engine.Channels, channel => channel.Id == "mobile_cam_1");
        Assert.Contains(engine.Channels, channel => channel.Id == "mobile_cam_2" && channel.Name == "Audio Caméra Mobile 2");
        Assert.Contains("mobile_cam_2", added);
        Assert.DoesNotContain("mobile_cam_1", added);

        // Le son part au programme et le vumètre de la piste bouge.
        var master = engine.RenderMaster(4410);
        Assert.True(CountNonSilentFrames(master) > 1000);
        var track = engine.Channels.Single(channel => channel.Id == "mobile_cam_1");
        Assert.True(track.CurrentLevelDb > -30, $"niveau {track.CurrentLevelDb} dB");
    }

    [Fact]
    public async Task OldPhone_GetsNoAudioTransport()
    {
        using var server = new CameraServer(0) { VideoDecoderFactory = null };
        Assert.True(server.TryStart(out var detail), detail);
        using var phone = await PairAsync(server, "Ancien", withAudio: false);
        Assert.Equal("none", phone.Ack.GetProperty("audio_transport").GetString());
        Assert.Equal("none", server.ConnectedCameras["Cam-1"].AudioTransport);
    }

    [Fact]
    public void ChannelIds_FollowTheSlots()
    {
        Assert.Equal("mobile_cam_1", CameraAudioRouter.ChannelIdFor("Cam-1"));
        Assert.Equal("mobile_cam_15", CameraAudioRouter.ChannelIdFor("cam-15"));
        Assert.Equal("Audio Caméra Mobile 7", CameraAudioRouter.ChannelNameFor("Cam-7"));
    }

    private static async Task SendAudioBlock(ClientWebSocket socket, long timestampUs, short[] samples)
    {
        var packet = CameraVideoPacket.Encode(
            CameraVideoKind.AudioPcm,
            timestampUs,
            CameraAudioPayload.Encode(48000, 1, ToBytes(samples)));
        await socket.SendAsync(packet, WebSocketMessageType.Binary, true, CancellationToken.None);
    }

    private static short[] Sine(int sampleRate, double frequency, double seconds, short amplitude)
    {
        var count = (int)Math.Round(sampleRate * seconds);
        var samples = new short[count];
        for (var i = 0; i < count; i++)
            samples[i] = (short)Math.Round(amplitude * Math.Sin(2 * Math.PI * frequency * i / sampleRate));
        return samples;
    }

    private static short[] StereoTone(short[] mono)
    {
        var samples = new short[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++)
        {
            samples[i * 2] = mono[i];
            samples[(i * 2) + 1] = mono[i];
        }

        return samples;
    }

    private static byte[] ToBytes(short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static int CountNonSilentFrames(byte[] stereoPcm)
    {
        var frames = 0;
        for (var i = 0; i + 3 < stereoPcm.Length; i += 4)
        {
            if (stereoPcm[i] != 0 || stereoPcm[i + 1] != 0 || stereoPcm[i + 2] != 0 || stereoPcm[i + 3] != 0)
                frames++;
        }

        return frames;
    }

    private static async Task<PairedPhone> PairAsync(CameraServer server, string name, bool withAudio)
    {
        var ticket = server.IssuePairingTicket("EECC Studio", "10.8.0.4");
        var socket = new ClientWebSocket();
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.ListeningPort}/camera/control"), timeout.Token);

        var handshake = new Dictionary<string, object>
        {
            ["type"] = "handshake",
            ["role"] = "camera_source",
            ["token"] = ticket.Token,
            ["reconnect"] = false,
            ["display_name"] = name,
            ["device_model"] = "SYNTHETIC_TEST_CLIENT",
            ["video_codecs"] = new[] { "jpeg" },
        };
        if (withAudio)
            handshake["audio_codecs"] = new[] { "pcm_s16le" };
        await socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(handshake)), WebSocketMessageType.Text, true, CancellationToken.None);

        var buffer = new byte[8192];
        using var message = new MemoryStream();
        using var receiveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, receiveTimeout.Token);
            message.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        var ack = JsonDocument.Parse(message.ToArray()).RootElement.Clone();
        Assert.Equal("handshake_ack", ack.GetProperty("type").GetString());
        return new PairedPhone(socket, ack);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(20);
        }

        throw new TimeoutException("La condition attendue n'a pas été atteinte.");
    }

    private sealed class PairedPhone : IDisposable
    {
        public PairedPhone(ClientWebSocket socket, JsonElement ack)
        {
            Socket = socket;
            Ack = ack;
        }

        public ClientWebSocket Socket { get; }
        public JsonElement Ack { get; }

        public void Dispose() => Socket.Dispose();
    }
}
