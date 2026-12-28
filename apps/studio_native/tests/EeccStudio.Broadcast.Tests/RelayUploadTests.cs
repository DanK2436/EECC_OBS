using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using EeccStudio.Broadcast;
using EeccStudio.Core.Network;
using Xunit;
using Xunit.Abstractions;

namespace EeccStudio.Broadcast.Tests;

/// <summary>
/// Le relais EECC TV de bout en bout, avec un faux stockage local bridé au débit d'une
/// connexion d'église. Rien ne part sur Internet.
/// </summary>
public class RelayUploadTests
{
    private readonly ITestOutputHelper _log;

    public RelayUploadTests(ITestOutputHelper log) => _log = log;

    [Fact]
    public void Quality_FollowsTheMeasuredUpload()
    {
        Assert.Equal(1080, PublicProgramRelay.Qualities[PublicProgramRelay.ChooseQuality(20000)].Height);
        var church = PublicProgramRelay.Qualities[PublicProgramRelay.ChooseQuality(3000)];
        Assert.Equal((720, 1500), (church.Height, church.VideoKbps));   // connexion mesurée à 3 Mbit/s
        Assert.Equal(480, PublicProgramRelay.Qualities[PublicProgramRelay.ChooseQuality(1500)].Height);
        Assert.Equal(360, PublicProgramRelay.Qualities[PublicProgramRelay.ChooseQuality(100)].Height);
    }

    [Fact]
    public void Playlist_OnlyListsSegmentsThatAreOnline()
    {
        const string local = "#EXTM3U\n#EXT-X-VERSION:6\n#EXT-X-TARGETDURATION:2\n#EXT-X-MEDIA-SEQUENCE:10\n" +
            "#EXTINF:2.0,\nseg_a_00010.ts\n#EXTINF:2.0,\nseg_a_00011.ts\n#EXTINF:2.0,\nseg_a_00012.ts\n#EXTINF:2.0,\nseg_a_00013.ts\n";
        var online = new HashSet<string> { "seg_a_00010.ts", "seg_a_00012.ts" };

        var published = PublicProgramRelay.OnlinePlaylist(local, online)!;

        // Le trou (11) coupe la suite ; le 13, pas encore envoyé, n'est pas annoncé.
        Assert.Equal(new[] { "seg_a_00012.ts" }, PublicProgramRelay.ParseSegments(published).ToArray());
        Assert.Contains("#EXT-X-MEDIA-SEQUENCE:12", published);
        Assert.Null(PublicProgramRelay.OnlinePlaylist(local, new HashSet<string>()));

        // Après une baisse de qualité, le lecteur doit toujours compter la coupure.
        var cut = local.Replace("#EXTINF:2.0,\nseg_a_00012.ts", "#EXT-X-DISCONTINUITY\n#EXTINF:2.0,\nseg_a_00012.ts");
        var all = new HashSet<string> { "seg_a_00010.ts", "seg_a_00011.ts", "seg_a_00012.ts", "seg_a_00013.ts" };
        Assert.DoesNotContain("DISCONTINUITY-SEQUENCE", PublicProgramRelay.OnlinePlaylist(cut, all, 1)!);
        // La ligne écrite par ffmpeg, relative à son dernier démarrage, est remplacée.
        var fromFfmpeg = local.Replace("#EXT-X-VERSION:6\n", "#EXT-X-VERSION:6\n#EXT-X-DISCONTINUITY-SEQUENCE:1\n");
        var second = PublicProgramRelay.OnlinePlaylist(fromFfmpeg, all, 2)!;
        Assert.Contains("#EXT-X-DISCONTINUITY-SEQUENCE:2", second);
        Assert.Single(second.Split('\n'), line => line.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE"));
    }

    [SkippableTheory]
    [InlineData(3_000, 720)]   // la connexion mesurée chez l'église : le direct passait mal en 1080p
    [InlineData(1_200, 360)]
    public async Task Live_StaysUpToDate_OnASlowConnection(int uploadKbps, int maxHeight)
    {
        Skip.If(FfmpegLocator.Find() == null);
        await using var storage = new FakeStorage(uploadKbps);
        using var variables = new CloudOverride(storage.Url);
        using var program = new NoisyProgram();
        var relay = new PublicProgramRelay { RenderAudio = frames => new byte[frames * 4] };
        try
        {
            var ready = await relay.StartAsync($"http://127.0.0.1:{program.Port}/live/stream");
            Assert.True(ready, relay.Detail);

            await Task.Delay(25_000);

            var playlist = Encoding.UTF8.GetString(storage.Files["program/index.m3u8"]);
            var segments = PublicProgramRelay.ParseSegments(playlist);
            var age = (DateTime.UtcNow - storage.PlaylistWrittenAt).TotalSeconds;
            _log.WriteLine($"{relay.Detail}\n{relay.Quality.Height}p {relay.Quality.VideoKbps} k ; playlist vieille de {age:0.0} s ; {segments.Count} segments");

            Assert.True(relay.Quality.Height <= maxHeight, $"qualité {relay.Quality.Height}p");
            Assert.True(age < 10, $"playlist vieille de {age:0.0} s : le direct se fige");
            Assert.NotEmpty(segments);
            Assert.All(segments, name => Assert.True(storage.Files.ContainsKey("program/" + name), name + " annoncé mais absent"));
            Assert.True(relay.IsHealthy);
        }
        finally
        {
            relay.Stop();
        }
    }

    [SkippableFact]
    public async Task Live_LowersQuality_WhenTheConnectionDegrades()
    {
        Skip.If(FfmpegLocator.Find() == null);
        await using var storage = new FakeStorage(12_000);
        using var variables = new CloudOverride(storage.Url);
        using var program = new NoisyProgram();
        var relay = new PublicProgramRelay { RenderAudio = frames => new byte[frames * 4] };
        try
        {
            Assert.True(await relay.StartAsync($"http://127.0.0.1:{program.Port}/live/stream"), relay.Detail);
            Assert.Equal(1080, relay.Quality.Height);
            await Task.Delay(6_000);

            storage.Kbps = 2_500;   // la connexion s'effondre pendant le culte
            await Task.Delay(50_000);

            var playlist = Encoding.UTF8.GetString(storage.Files["program/index.m3u8"]);
            var segments = PublicProgramRelay.ParseSegments(playlist);
            var age = (DateTime.UtcNow - storage.PlaylistWrittenAt).TotalSeconds;
            _log.WriteLine($"{relay.Quality.Height}p {relay.Quality.VideoKbps} k ; playlist vieille de {age:0.0} s\n{playlist}");

            Assert.True(relay.Quality.VideoKbps <= 1500, $"{relay.Quality.Height}p {relay.Quality.VideoKbps} k");
            Assert.True(age < 10, $"playlist vieille de {age:0.0} s : le direct se fige");
            Assert.NotEmpty(segments);
            Assert.All(segments, name => Assert.True(storage.Files.ContainsKey("program/" + name), name + " annoncé mais absent"));
            Assert.Single(playlist.Split('\n'), line => line.StartsWith("#EXT-X-DISCONTINUITY-SEQUENCE"));
            Assert.True(relay.IsHealthy);
        }
        finally
        {
            relay.Stop();
        }
    }

    [SkippableFact]
    public async Task RefusedUpload_IsExplained_AndNothingIsAnnounced()
    {
        Skip.If(FfmpegLocator.Find() == null);
        await using var storage = new FakeStorage(100_000) { Refuse = true };
        using var variables = new CloudOverride(storage.Url);
        var relay = new PublicProgramRelay();

        var ready = await relay.StartAsync("http://127.0.0.1:9/live/stream");

        Assert.False(ready);
        Assert.Contains("403", relay.Detail);
    }

    private sealed class CloudOverride : IDisposable
    {
        private readonly string? _url = Environment.GetEnvironmentVariable("EECC_SUPABASE_URL");
        private readonly string? _anon = Environment.GetEnvironmentVariable("EECC_SUPABASE_ANON_KEY");

        public CloudOverride(string url)
        {
            Environment.SetEnvironmentVariable("EECC_SUPABASE_URL", url);
            Environment.SetEnvironmentVariable("EECC_SUPABASE_ANON_KEY", "essai-local");
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("EECC_SUPABASE_URL", _url);
            Environment.SetEnvironmentVariable("EECC_SUPABASE_ANON_KEY", _anon);
        }
    }

    /// <summary>Stockage local qui lit les envois au débit indiqué, partagé entre tous les envois.</summary>
    private sealed class FakeStorage : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private volatile int _kbps;
        private readonly SemaphoreSlim _uplink = new(1);

        public ConcurrentDictionary<string, byte[]> Files { get; } = new();
        public DateTime PlaylistWrittenAt { get; private set; }
        public bool Refuse { get; init; }
        public int Kbps { set => _kbps = value; }
        public string Url { get; }

        public FakeStorage(int kbps)
        {
            _kbps = kbps;
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://localhost:{port}";
            _listener.Prefixes.Add(Url + "/");
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        private async Task AcceptAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch { return; }
                _ = Task.Run(() => HandleAsync(context));
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            try
            {
                var name = context.Request.Url!.AbsolutePath.Replace("/storage/v1/object/live/", "");
                using var body = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(body);
                if (context.Request.HttpMethod == "POST")
                {
                    await _uplink.WaitAsync();
                    try { await Task.Delay(TimeSpan.FromSeconds(body.Length / (_kbps * 1000 / 8.0))); }
                    finally { _uplink.Release(); }
                    if (Refuse)
                    {
                        context.Response.StatusCode = 403;
                        await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("{\"message\":\"refusé\"}"));
                    }
                    else
                    {
                        Files[name] = body.ToArray();
                        if (name.EndsWith("index.m3u8", StringComparison.Ordinal))
                            PlaylistWrittenAt = DateTime.UtcNow;
                    }
                }
                context.Response.Close();
            }
            catch { /* envoi abandonné */ }
        }

        public ValueTask DisposeAsync()
        {
            _listener.Close();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Un programme qui bouge sans cesse (image bruitée), pour que l'encodeur utilise tout son débit.</summary>
    private sealed class NoisyProgram : IDisposable
    {
        private readonly CameraServer _server;
        private readonly CancellationTokenSource _stop = new();

        public int Port { get; }

        public NoisyProgram()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var directory = Path.Combine(Path.GetTempPath(), "eecc-noise-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            using (var make = Process.Start(new ProcessStartInfo(FfmpegLocator.Find()!,
                $"-v error -f lavfi -i testsrc2=s=1280x720:r=30 -vf noise=alls=40:allf=t -frames:v 12 \"{Path.Combine(directory, "n%02d.jpg")}\"")
            { UseShellExecute = false, CreateNoWindow = true })!)
                make.WaitForExit();
            var frames = Directory.GetFiles(directory).Select(File.ReadAllBytes).ToArray();
            Directory.Delete(directory, true);

            _server = new CameraServer(port: Port);
            Assert.True(_server.TryStart(out var detail), detail);
            _server.ActiveProgramFrameBytes = frames[0];
            _server.StartStreaming();
            _ = Task.Run(async () =>
            {
                for (var i = 0; !_stop.IsCancellationRequested; i++)
                {
                    _server.ActiveProgramFrameBytes = frames[i % frames.Length];
                    await Task.Delay(33);
                }
            });
        }

        public void Dispose()
        {
            _stop.Cancel();
            _server.StopStreaming();
            _server.Stop();
        }
    }
}
