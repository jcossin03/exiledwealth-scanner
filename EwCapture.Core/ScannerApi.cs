using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace EwCapture.Core;

public sealed record LinkResult(string Token, int DeviceId, string AccountName);

/// <param name="MapItems">This server takes waystones and tablets (<see cref="ItemCopyQueue"/>).</param>
/// <param name="MapMods">And each map's mod list (<see cref="MapReadQueue"/>).</param>
public sealed record WhoAmI(string AccountName, int DeviceId, string DeviceName, bool MapItems = false, bool MapMods = false);

public enum UploadOutcome
{
    Stored,
    /// <summary>The server will never accept this file (bad format, too large).</summary>
    Rejected,
    /// <summary>Token revoked or unknown: the user needs to link again.</summary>
    Unlinked,
    /// <summary>Rate limit, server error or no connection: try again later.</summary>
    RetryLater,
}

public static class UploadOutcomeExtensions
{
    /// <summary>The server won't take more right now (a 401, or a 429, 5xx or no connection): nothing else goes in the same drain.</summary>
    public static bool StopsDrain(this UploadOutcome o) => o is UploadOutcome.Unlinked or UploadOutcome.RetryLater;
}

public sealed class ScannerException(string message) : Exception(message)
{
    /// <summary>The server answered 401: the token is unknown or revoked.</summary>
    public bool Unauthorized { get; init; }
}

/// <summary>
/// How a sync went, and per read in the body: null when stored, else why not. On a 429 or 503 the
/// server may say how long to wait (Retry-After); the caller holds off at least that long.
/// </summary>
public sealed record SyncResult(UploadOutcome Outcome, IReadOnlyList<string?> ReadErrors, TimeSpan? RetryAfter = null);

/// <summary>
/// How sending items or map lists went: how many the server stored and how many it refused one by one.
/// <paramref name="NotTaken"/>: this server doesn't take them at all (a 404).
/// </summary>
public sealed record ItemsResult(UploadOutcome Outcome, int Stored = 0, int Refused = 0, TimeSpan? RetryAfter = null, bool NotTaken = false);

/// <summary>Client for the /api/scanner/* routes on the Exiled Wealth Worker.</summary>
public sealed class ScannerApi(HttpClient http, string? token = null)
{
    public string? Token { get; private set; } = token;

    /// <summary>Optional sink for one line per upload, so failures can be diagnosed.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Drop the token after an unlink; the next call needs a fresh link.</summary>
    public void Forget() => Token = null;

    public async Task<LinkResult> LinkAsync(string code, string deviceName, CancellationToken ct = default)
    {
        using var res = await http.PostAsJsonAsync("api/scanner/link", new { code, deviceName }, ct);
        if (!res.IsSuccessStatusCode) throw new ScannerException(await ErrorText(res, ct));
        var body = await res.Content.ReadFromJsonAsync<LinkResult>(CaptureMeta.Json, ct)
            ?? throw new ScannerException("empty response");
        Token = body.Token;
        return body;
    }

    /// <summary>Who the token belongs to, or null if it no longer works.</summary>
    public async Task<WhoAmI?> WhoAmIAsync(CancellationToken ct = default)
    {
        using var req = Authed(HttpMethod.Get, "api/scanner/whoami");
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.Unauthorized) return null;
        if (!res.IsSuccessStatusCode) throw new ScannerException(await ErrorText(res, ct));
        return await res.Content.ReadFromJsonAsync<WhoAmI>(CaptureMeta.Json, ct);
    }

    public async Task<UploadOutcome> UploadCaptureAsync(byte[] png, string metaJson, CancellationToken ct = default)
    {
        using var form = CaptureForm(png, metaJson);
        using var req = Authed(HttpMethod.Post, "api/scanner/captures");
        req.Content = form;
        return await Send(req, $"{png.Length:N0} bytes", ct);
    }

    /// <summary>Every waiting read and seen note in one request (see <see cref="SnapshotQueue.SyncAsync"/>).</summary>
    public async Task<SyncResult> SyncAsync(string bodyJson, CancellationToken ct = default)
    {
        using var req = Authed(HttpMethod.Post, "api/scanner/sync");
        req.Content = new StringContent(bodyJson, System.Text.Encoding.UTF8, "application/json");
        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (HttpRequestException e) { Log?.Invoke($"sync failed to connect: {e.Message}"); return new(UploadOutcome.RetryLater, []); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { Log?.Invoke("sync timed out"); return new(UploadOutcome.RetryLater, []); }
        using (res)
        {
            var status = (int)res.StatusCode;
            if (!res.IsSuccessStatusCode)
            {
                Log?.Invoke($"sync {status}: {await ErrorText(res, ct)}");
                var outcome = status switch { 401 => UploadOutcome.Unlinked, 400 or 413 or 415 => UploadOutcome.Rejected, _ => UploadOutcome.RetryLater };
                return new(outcome, [], outcome == UploadOutcome.RetryLater ? RetryAfter(res) : null);
            }
            var errors = new List<string?>();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("reads", out var reads))
                foreach (var r in reads.EnumerateArray()) errors.Add(r.TryGetProperty("error", out var e) ? e.GetString() ?? "refused" : null);
            Log?.Invoke($"sync {status}: {errors.Count(e => e is null)} of {errors.Count} reads stored");
            return new(UploadOutcome.Stored, errors);
        }
    }

    /// <summary>A request of waystones and tablets ("items") or map lists ("maps"): see <see cref="ReadQueue.SyncAsync"/>.</summary>
    public async Task<ItemsResult> SendReadsAsync(string list, string bodyJson, CancellationToken ct = default)
    {
        using var req = Authed(HttpMethod.Post, $"api/scanner/{list}");
        req.Content = new StringContent(bodyJson, System.Text.Encoding.UTF8, "application/json");
        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (HttpRequestException e) { Log?.Invoke($"{list} failed to connect: {e.Message}"); return new(UploadOutcome.RetryLater); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { Log?.Invoke($"{list} timed out"); return new(UploadOutcome.RetryLater); }
        using (res)
        {
            var status = (int)res.StatusCode;
            if (!res.IsSuccessStatusCode)
            {
                Log?.Invoke($"{list} {status}: {await ErrorText(res, ct)}");
                var outcome = status switch { 401 => UploadOutcome.Unlinked, 400 or 404 or 413 or 415 => UploadOutcome.Rejected, _ => UploadOutcome.RetryLater };
                return new(outcome, RetryAfter: outcome == UploadOutcome.RetryLater ? RetryAfter(res) : null, NotTaken: status == 404);
            }
            int stored = 0, refused = 0;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty(list, out var answers))
                foreach (var i in answers.EnumerateArray())
                    if (i.TryGetProperty("stored", out var s) && s.ValueKind == JsonValueKind.True) stored++; else refused++;
            Log?.Invoke($"{list} {status}: {stored} stored, {refused} refused");
            return new(UploadOutcome.Stored, stored, refused);
        }
    }

    /// <summary>
    /// The slot layouts, or null when the copy we hold (<paramref name="haveETag"/>, as the server gave it) is still current.
    /// </summary>
    public async Task<(string Json, string? ETag)?> GetLayoutsAsync(string? haveETag, CancellationToken ct = default)
    {
        using var req = Authed(HttpMethod.Get, "api/scanner/layouts");
        if (haveETag is not null) req.Headers.TryAddWithoutValidation("If-None-Match", $"\"{haveETag}\"");
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NotModified) return null;
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new ScannerException("scanner is not linked") { Unauthorized = true };
        if (!res.IsSuccessStatusCode) throw new ScannerException(await ErrorText(res, ct));
        var json = await res.Content.ReadAsStringAsync(ct);
        return (json, res.Headers.ETag?.Tag.Trim('"'));
    }

    async Task<UploadOutcome> Send(HttpRequestMessage req, string what, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await http.SendAsync(req, ct); }
        catch (HttpRequestException e) { Log?.Invoke($"upload failed to connect: {e.Message}"); return UploadOutcome.RetryLater; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { Log?.Invoke("upload timed out"); return UploadOutcome.RetryLater; }
        using (res)
        {
            var status = (int)res.StatusCode;
            Log?.Invoke(res.IsSuccessStatusCode
                ? $"upload {status} ({what})"
                : $"upload {status} ({what}): {await ErrorText(res, ct)}");
            return status switch
            {
                >= 200 and < 300 => UploadOutcome.Stored,
                401 => UploadOutcome.Unlinked,
                400 or 413 or 415 => UploadOutcome.Rejected,
                _ => UploadOutcome.RetryLater,
            };
        }
    }

    /// <summary>
    /// The upload body. Part names are quoted by hand: .NET writes name=image bare,
    /// and the Workers form parser silently drops such parts ("missing image").
    /// </summary>
    public static MultipartFormDataContent CaptureForm(byte[] png, string metaJson)
    {
        var form = new MultipartFormDataContent();
        var image = new ByteArrayContent(png);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        image.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            { Name = "\"image\"", FileName = "\"capture.png\"" };
        form.Add(image);
        var meta = new StringContent(metaJson);
        meta.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"meta\"" };
        form.Add(meta);
        return form;
    }

    HttpRequestMessage Authed(HttpMethod method, string path)
    {
        if (Token is null) throw new ScannerException("scanner is not linked");
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return req;
    }

    /// <summary>The Retry-After header as a wait, whether it came as seconds or as a date; null when absent or malformed.</summary>
    internal static TimeSpan? RetryAfter(HttpResponseMessage res)
    {
        var h = res.Headers.RetryAfter;
        if (h?.Delta is { } delta) return delta;
        if (h?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }

    static async Task<string> ErrorText(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { } msg) return msg;
        }
        catch (JsonException) { }
        return $"server returned {(int)res.StatusCode}";
    }
}
