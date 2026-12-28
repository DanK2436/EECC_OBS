using System.Net;
using EeccStudio.Broadcast;
using Xunit;

namespace EeccStudio.Broadcast.Tests;

[CollectionDefinition("serveur", DisableParallelization = true)]
public sealed class ServerCollection
{
}

[Collection("serveur")]
public sealed class ServerAddressTests : IDisposable
{
    private readonly string _before = EeccCloud.SettingsPath;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "eecc-serveur-" + Guid.NewGuid().ToString("N"));

    public ServerAddressTests() => EeccCloud.SettingsPath = Path.Combine(_folder, "serveur.json");

    public void Dispose()
    {
        EeccCloud.SettingsPath = _before;
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    [Theory]
    [InlineData("192.168.1.20", "http://192.168.1.20")]
    [InlineData(" http://10.0.0.5:8080/ ", "http://10.0.0.5:8080")]
    [InlineData("pc-regie", "http://pc-regie")]
    [InlineData("api.mon-eglise.org", "https://api.mon-eglise.org")]
    public void AnAddressIsCompleted(string typed, string expected) =>
        Assert.Equal(expected, EeccCloud.NormalizeAddress(typed));

    [Theory]
    [InlineData("")]
    [InlineData("http://api.mon-eglise.org")]
    [InlineData("http://8.8.8.8")]
    [InlineData("ftp://192.168.1.20")]
    [InlineData("https://api.mon-eglise.org/chemin")]
    public void AnUnsafeOrUnreadableAddressIsRefused(string typed) =>
        Assert.Throws<ArgumentException>(() => EeccCloud.NormalizeAddress(typed));

    [Fact]
    public void TheSavedServerReplacesSupabaseUntilItIsForgotten()
    {
        Assert.Equal(EeccCloud.ProjectUrl, EeccCloud.Resolve().Url);
        EeccCloud.Save("http://192.168.1.20", "eecc_public_essai");
        Assert.Equal(("http://192.168.1.20", "eecc_public_essai"), EeccCloud.Resolve());
        Assert.StartsWith("http://192.168.1.20/storage/", PublicProgramRelay.PlaybackUrl);
        Assert.True(EeccTvReplays.IsValidLink("http://192.168.1.20/archive/a/replay.mp4"));
        Assert.False(EeccTvReplays.IsValidLink("http://192.168.1.99/archive/a/replay.mp4"));
        EeccCloud.Forget();
        Assert.Equal(EeccCloud.ProjectUrl, EeccCloud.Resolve().Url);
    }

    [Fact]
    public void ABrokenFileDoesNotStopTheStudio()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(EeccCloud.SettingsPath, "{ abîmé");
        EeccCloud.SettingsPath = EeccCloud.SettingsPath;
        Assert.Equal(EeccCloud.ProjectUrl, EeccCloud.Resolve().Url);
    }

    [Fact]
    public async Task TheAddressAloneIsEnoughToFindTheServer()
    {
        var found = await EeccCloud.DiscoverAsync(
            "192.168.1.20", new Answer("{\"name\":\"EECC\",\"anon_key\":\"eecc_public_essai\"}"));
        Assert.Equal(("http://192.168.1.20", "eecc_public_essai"), found);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => EeccCloud.DiscoverAsync("192.168.1.20", new Answer("<html>une box</html>")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => EeccCloud.DiscoverAsync("192.168.1.20", new Answer("{\"name\":\"autre\",\"anon_key\":\"x\"}")));
    }

    private sealed class Answer(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("/eecc/serveur", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
