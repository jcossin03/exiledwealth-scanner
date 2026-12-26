using System.Text.Json;

namespace EwCapture.Core;

/// <summary>
/// Waystones and tablets read off the screen (ItemTooltip), waiting on disk until the server has them, oldest first.
/// One small file each. The server calls them item copies: their text is in the format of the game's own Ctrl+C.
/// </summary>
public sealed class ItemCopyQueue(string dir)
{
    sealed record Entry(DateTimeOffset At, string Text);

    static long _sequence;
    public string Directory { get; } = dir;

    /// <summary>The server takes up to this many copies in one request.</summary>
    public const int MaxPerRequest = 25;
    /// <summary>A PC that can't reach the server keeps this many; older ones go first. A long day of maps is a few hundred.</summary>
    public const int MaxWaiting = 300;

    public void Enqueue(DateTimeOffset at, string text)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Interlocked.Increment(ref _sequence):D8}";
        var tmp = Path.Combine(Directory, id + ".json.tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Entry(at, text), CaptureMeta.Json));
        File.Move(tmp, Path.Combine(Directory, id + ".json"));
        foreach (var old in Pending().SkipLast(MaxWaiting)) File.Delete(Path.Combine(Directory, old + ".json"));
    }

    public IReadOnlyList<string> Pending() =>
        System.IO.Directory.Exists(Directory)
            ? System.IO.Directory.EnumerateFiles(Directory, "*.json").Select(p => Path.GetFileNameWithoutExtension(p)!).Order(StringComparer.Ordinal).ToList()
            : [];

    /// <summary>Drops everything waiting: the player turned copies off, or the server doesn't take them.</summary>
    public int Clear()
    {
        var ids = Pending();
        foreach (var id in ids) File.Delete(Path.Combine(Directory, id + ".json"));
        return ids.Count;
    }

    /// <summary>
    /// Everything waiting, 25 copies a request. A request the server answered is done with, whatever it said
    /// of each copy (one it refuses is not a waystone or tablet to it, and never will be); so is one it
    /// refused whole. On a failure that isn't the copies' fault they wait for the next try. Returns how many
    /// were stored, how the last request went, how long the server asked us to wait, and whether it said it
    /// doesn't take item copies at all (then nothing is left waiting).
    /// </summary>
    public async Task<(int Sent, UploadOutcome Outcome, TimeSpan? RetryAfter, bool NotTaken)> SyncAsync(ScannerApi api, CancellationToken ct = default)
    {
        int sent = 0;
        while (true)
        {
            var ids = Pending().Take(MaxPerRequest).ToList();
            if (ids.Count == 0) return (sent, UploadOutcome.Stored, null, false);
            var items = new List<object>();
            foreach (var id in ids)
            {
                try
                {
                    var e = JsonSerializer.Deserialize<Entry>(await File.ReadAllTextAsync(Path.Combine(Directory, id + ".json"), ct), CaptureMeta.Json);
                    if (e?.Text is not null) items.Add(new { at = e.At, text = e.Text });
                }
                catch (FileNotFoundException) { }
                catch (JsonException) { } // unreadable: deleted with the batch below
            }
            if (items.Count > 0)
            {
                var res = await api.SendItemsAsync(JsonSerializer.Serialize(new { items }, CaptureMeta.Json), ct);
                if (res.Outcome is UploadOutcome.Unlinked or UploadOutcome.RetryLater) return (sent, res.Outcome, res.RetryAfter, false);
                sent += res.Stored;
                if (res.Outcome == UploadOutcome.Rejected)
                {
                    // The server won't have these (or, on a 404, any): nothing to gain by keeping them.
                    if (res.NotTaken) Clear(); else Delete(ids);
                    return (sent, res.Outcome, null, res.NotTaken);
                }
            }
            Delete(ids);
            if (ids.Count < MaxPerRequest) return (sent, UploadOutcome.Stored, null, false);
        }
    }

    void Delete(IEnumerable<string> ids)
    {
        foreach (var id in ids) File.Delete(Path.Combine(Directory, id + ".json"));
    }
}
