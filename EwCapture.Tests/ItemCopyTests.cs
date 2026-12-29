using System.Net;
using System.Text.Json;
using EwCapture.Core;

namespace EwCapture.Tests;

public class ItemCopyTests
{
    // As the game copies them (patch 0.5.5, English client), captured on 2026-11-14.
    const string Tablet = "Item Class: Tablet\nRarity: Rare\nMythical Challenge\nIrradiated Tablet\n--------\nItem Level: 81\n--------\n{ Implicit Modifier }\nAdds Irradiated to a Map\n3 uses remaining\n--------\n{ Prefix Modifier \"Brimming\" (Tier: 1) }\nMap has 29(25-35)% increased number of Rare Monsters\n--------\nCan be used in a personal Map Device to add modifiers to a Map.";
    const string Waystone = "Item Class: Waystones\nRarity: Normal\nWaystone (Tier 15)\n--------\nRevives Available: 5\n--------\nItem Level: 79\n--------\nCan be used in a Map Device, allowing you to enter a Map. Waystones can only be used once.";

    static readonly DateTime T0 = new(2026, 12, 11, 20, 0, 0, DateTimeKind.Utc);
    static DateTime At(double seconds) => T0.AddSeconds(seconds);

    static (ItemCopyQueue Queue, List<JsonElement> Bodies, ScannerApi Api) Setup(Func<int, HttpResponseMessage> answer)
    {
        var bodies = new List<JsonElement>();
        var http = new HttpClient(new Handler(async r =>
        {
            Assert.Equal("/api/scanner/items", r.RequestUri!.AbsolutePath);
            bodies.Add(JsonDocument.Parse(await r.Content!.ReadAsStringAsync()).RootElement);
            return answer(bodies.Count);
        })) { BaseAddress = new Uri("https://dev.example/") };
        return (new ItemCopyQueue(Directory.CreateTempSubdirectory().FullName), bodies, new ScannerApi(http, "ewd_test"));
    }

    static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    [Fact]
    public async Task WaitingCopiesGoUpOldestFirstAndAreDoneWithOnceAnswered()
    {
        var (q, bodies, api) = Setup(_ => Json(HttpStatusCode.OK, """{"league":"L","items":[{"stored":true},{"stored":false,"error":"not a waystone or tablet"}]}"""));
        var at = new DateTimeOffset(T0);
        q.Enqueue(at, Tablet);
        q.Enqueue(at.AddSeconds(5), Waystone);

        var (sent, outcome, _, notTaken) = await q.SyncAsync(api);

        Assert.Equal((1, UploadOutcome.Stored), (sent, outcome));
        var items = Assert.Single(bodies).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.StartsWith("Item Class: Tablet\n", items[0].GetProperty("text").GetString());
        Assert.Equal(at, items[0].GetProperty("at").GetDateTimeOffset());
        Assert.Equal(Waystone, items[1].GetProperty("text").GetString());
        Assert.False(notTaken);
        Assert.Empty(q.Pending()); // the refused one too: the server will never take it
    }

    [Fact]
    public async Task ManyCopiesGoUpTwentyFiveARequest()
    {
        var (q, bodies, api) = Setup(n => Json(HttpStatusCode.OK, $$"""{"items":[{{string.Join(",", Enumerable.Repeat("""{"stored":true}""", n == 1 ? 25 : 5))}}]}"""));
        for (var i = 0; i < 30; i++) q.Enqueue(new DateTimeOffset(At(i)), Waystone);
        var (sent, outcome, _, notTaken) = await q.SyncAsync(api);
        Assert.Equal((30, UploadOutcome.Stored), (sent, outcome));
        Assert.Equal([25, 5], bodies.Select(b => b.GetProperty("items").GetArrayLength()));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, UploadOutcome.RetryLater)]
    [InlineData(HttpStatusCode.ServiceUnavailable, UploadOutcome.RetryLater)]
    [InlineData(HttpStatusCode.Unauthorized, UploadOutcome.Unlinked)]
    [InlineData((HttpStatusCode)426, UploadOutcome.RetryLater)]
    public async Task CopiesWaitWhenTheServerCantTakeThemNow(HttpStatusCode status, UploadOutcome expected)
    {
        var (q, _, api) = Setup(_ => Json(status, """{"error":"later"}"""));
        q.Enqueue(new DateTimeOffset(T0), Waystone);
        var (sent, outcome, _, notTaken) = await q.SyncAsync(api);
        Assert.Equal((0, expected), (sent, outcome));
        Assert.Single(q.Pending());
    }

    [Fact]
    public async Task AServerThatDoesntTakeCopiesGetsNoneAndNoneAreKept()
    {
        var (q, bodies, api) = Setup(_ => Json(HttpStatusCode.NotFound, """{"error":"not found"}"""));
        for (var i = 0; i < 30; i++) q.Enqueue(new DateTimeOffset(At(i)), Waystone);
        var (sent, outcome, _, notTaken) = await q.SyncAsync(api);
        Assert.Equal((0, UploadOutcome.Rejected), (sent, outcome));
        Assert.True(notTaken);
        Assert.Single(bodies); // one request was enough to learn it
        Assert.Empty(q.Pending());
    }

    [Fact]
    public void AnOfflinePcKeepsOnlyTheNewestCopies()
    {
        var q = new ItemCopyQueue(Directory.CreateTempSubdirectory().FullName);
        for (var i = 0; i < ItemCopyQueue.MaxWaiting + 5; i++) q.Enqueue(new DateTimeOffset(At(i)), Waystone);
        Assert.Equal(ItemCopyQueue.MaxWaiting, q.Pending().Count);
        Assert.Equal(ItemCopyQueue.MaxWaiting, q.Clear());
        Assert.Empty(q.Pending());
    }

    [Fact]
    public async Task MapListsGoUpTheSameWayTenARequest()
    {
        var bodies = new List<JsonElement>();
        var http = new HttpClient(new Handler(async r =>
        {
            Assert.Equal("/api/scanner/maps", r.RequestUri!.AbsolutePath);
            bodies.Add(JsonDocument.Parse(await r.Content!.ReadAsStringAsync()).RootElement);
            return Json(HttpStatusCode.OK, $$"""{"league":"L","maps":[{{string.Join(",", Enumerable.Repeat("""{"stored":true}""", bodies.Count == 1 ? 10 : 2))}}]}""");
        })) { BaseAddress = new Uri("https://dev.example/") };
        var q = new MapReadQueue(Directory.CreateTempSubdirectory().FullName);
        for (var i = 0; i < 12; i++) q.Enqueue(new DateTimeOffset(At(i)), new(i == 0 ? null : "Slick", ["29% more Monster Life", "+26% Monster Elemental Resistances"], []));

        var (sent, outcome, _, notTaken) = await q.SyncAsync(new ScannerApi(http, "ewd_test"));

        Assert.Equal((12, UploadOutcome.Stored, false), (sent, outcome, notTaken));
        Assert.Equal([10, 2], bodies.Select(b => b.GetProperty("maps").GetArrayLength()));
        var (unnamed, named) = (bodies[0].GetProperty("maps")[0], bodies[0].GetProperty("maps")[1]);
        Assert.False(unnamed.TryGetProperty("area", out var none) && none.ValueKind != JsonValueKind.Null);
        Assert.Equal("Slick", named.GetProperty("area").GetString());
        Assert.Equal(["29% more Monster Life", "+26% Monster Elemental Resistances"], named.GetProperty("mods").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(new DateTimeOffset(At(1)), named.GetProperty("at").GetDateTimeOffset());
        Assert.Empty(q.Pending());
    }

    [Fact]
    public async Task WhoAmISaysWhetherTheServerTakesCopies()
    {
        ScannerApi Api(string body) => new(new HttpClient(new Handler(_ => Task.FromResult(Json(HttpStatusCode.OK, body)))) { BaseAddress = new Uri("https://dev.example/") }, "ewd_test");
        Assert.True((await Api("""{"accountName":"a#1","deviceId":1,"deviceName":"PC","mapItems":true}""").WhoAmIAsync())!.MapItems);
        Assert.True((await Api("""{"accountName":"a#1","deviceId":1,"deviceName":"PC","mapItems":true,"mapMods":true}""").WhoAmIAsync())!.MapMods);
        Assert.False((await Api("""{"accountName":"a#1","deviceId":1,"deviceName":"PC"}""").WhoAmIAsync())!.MapItems); // the live site, for now
    }

    sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> f) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => f(request);
    }
}
