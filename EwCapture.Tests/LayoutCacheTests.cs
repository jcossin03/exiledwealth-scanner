using System.Net;
using System.Text;
using EwCapture.Core;
using EwCapture.Core.Recognition;

namespace EwCapture.Tests;

public class LayoutCacheTests
{
    const string Json = """{"version":"1948","patch":"1.0","layouts":{}}""", Newer = """{"version":"1948","patch":"1.0","layouts":{},"gems":[]}""";
    readonly string _file = Path.Combine(Directory.CreateTempSubdirectory().FullName, "layouts.json");

    [Fact]
    public void KeepsTheServersWholeETagWithTheLayouts()
    {
        new LayoutCache(_file).Save(Json, "1948-0a1b2c3d-c66d2d06");
        var kept = new LayoutCache(_file).Load();
        Assert.Equal(("1948", "1948-0a1b2c3d-c66d2d06"), (kept!.Value.Set.Version, kept.Value.ETag));
    }

    [Fact]
    public void AnETagIsNotUsedForLayoutsItDoesntBelongTo()
    {
        var cache = new LayoutCache(_file);
        cache.Save(Json, "old");
        File.WriteAllText(_file, Newer); // an older scanner, which keeps no ETag, wrote its own
        Assert.Null(cache.Load()!.Value.ETag);
        cache.Save(Newer, null);
        Assert.Null(cache.Load()!.Value.ETag);
    }

    [Fact]
    public void NothingKeptIsNoLayouts() => Assert.Null(new LayoutCache(_file).Load());

    [Fact]
    public async Task UnchangedLayoutsAreNotDownloadedAgain()
    {
        const string etag = "\"1948-0a1b2c3d-c66d2d06\""; // more than the layouts' own version, as the server makes it
        int downloads = 0;
        var api = new ScannerApi(new HttpClient(new Server(req =>
        {
            if (req.Headers.TryGetValues("If-None-Match", out var have) && have.Single() == etag) return new(HttpStatusCode.NotModified);
            downloads++;
            var res = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Json, Encoding.UTF8, "application/json") };
            res.Headers.TryAddWithoutValidation("ETag", "W/" + etag); // Cloudflare marks it weak when it compresses
            return res;
        })) { BaseAddress = new Uri("https://dev.example/") }, "ewd_test");
        var cache = new LayoutCache(_file);

        var first = await api.GetLayoutsAsync(cache.Load()?.ETag);
        cache.Save(first!.Value.Json, first.Value.ETag);

        Assert.Null(await api.GetLayoutsAsync(cache.Load()?.ETag));
        Assert.Equal(1, downloads);
    }

    sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => Task.FromResult(answer(req));
    }
}
