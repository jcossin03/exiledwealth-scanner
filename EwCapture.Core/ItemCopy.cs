using System.Text.Json;

namespace EwCapture.Core;

/// <summary>
/// Waystones and tablets read off the screen (ItemTooltip), waiting on disk until the server has them, oldest first.
/// One small file each. The server calls them item copies: their text is in the format of the game's own Ctrl+C.
/// </summary>
public sealed class ItemCopyQueue(string dir) : ReadQueue(dir, "items", MaxPerRequest, MaxWaiting)
{
    /// <summary>The server takes up to this many copies in one request.</summary>
    public const int MaxPerRequest = 25;
    /// <summary>A PC that can't reach the server keeps this many; older ones go first. A long day of maps is a few hundred.</summary>
    public const int MaxWaiting = 300;

    public void Enqueue(DateTimeOffset at, string text) => Add(new { at, text });
}

/// <summary>The mod lists of the maps the player ran (MapList), waiting the same way. "mods" is the list, "area" the map's name if it was sure.</summary>
public sealed class MapReadQueue(string dir) : ReadQueue(dir, "maps", 10, 100)
{
    public void Enqueue(DateTimeOffset at, Recognition.MapListRead read) => Add(new { at, area = read.Area, mods = read.Mods });
}

/// <summary>
/// What the read key read, waiting on disk until the server has it, one file each and oldest first. A request to
/// api/scanner/<paramref name="list"/> holds up to <paramref name="maxPerRequest"/> of them, under that same name.
/// </summary>
public abstract class ReadQueue(string dir, string list, int maxPerRequest, int maxWaiting)
{
    static long _sequence;
    public string Directory { get; } = dir;

    /// <param name="entry">As the server takes it: what's written is what's sent.</param>
    protected void Add(object entry)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var id = $"{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Interlocked.Increment(ref _sequence):D8}";
        var tmp = Path.Combine(Directory, id + ".json.tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(entry, CaptureMeta.Json));
        File.Move(tmp, Path.Combine(Directory, id + ".json"));
        foreach (var old in Pending().SkipLast(maxWaiting)) File.Delete(Path.Combine(Directory, old + ".json"));
    }

    public IReadOnlyList<string> Pending() =>
        System.IO.Directory.Exists(Directory)
            ? System.IO.Directory.EnumerateFiles(Directory, "*.json").Select(p => Path.GetFileNameWithoutExtension(p)!).Order(StringComparer.Ordinal).ToList()
            : [];

    /// <summary>Drops everything waiting: the server doesn't take these.</summary>
    public int Clear()
    {
        var ids = Pending();
        foreach (var id in ids) File.Delete(Path.Combine(Directory, id + ".json"));
        return ids.Count;
    }

    /// <summary>
    /// Everything waiting, a full request at a time. A request the server answered is done with, whatever it said
    /// of each entry (one it refuses is no waystone, tablet or map to it, and never will be); so is one it
    /// refused whole. On a failure that isn't the entries' fault they wait for the next try. Returns how many
    /// were stored, how the last request went, how long the server asked us to wait, and whether it said it
    /// doesn't take these at all (then nothing is left waiting).
    /// </summary>
    public async Task<(int Sent, UploadOutcome Outcome, TimeSpan? RetryAfter, bool NotTaken)> SyncAsync(ScannerApi api, CancellationToken ct = default)
    {
        int sent = 0;
        while (true)
        {
            var ids = Pending().Take(maxPerRequest).ToList();
            if (ids.Count == 0) return (sent, UploadOutcome.Stored, null, false);
            var entries = new List<JsonElement>();
            foreach (var id in ids)
            {
                try
                {
                    entries.Add(JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(Directory, id + ".json"), ct)));
                }
                catch (FileNotFoundException) { }
                catch (JsonException) { } // unreadable: deleted with the batch below
            }
            if (entries.Count > 0)
            {
                var res = await api.SendReadsAsync(list, JsonSerializer.Serialize(new Dictionary<string, object> { [list] = entries }, CaptureMeta.Json), ct);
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
            if (ids.Count < maxPerRequest) return (sent, UploadOutcome.Stored, null, false);
        }
    }

    void Delete(IEnumerable<string> ids)
    {
        foreach (var id in ids) File.Delete(Path.Combine(Directory, id + ".json"));
    }
}
