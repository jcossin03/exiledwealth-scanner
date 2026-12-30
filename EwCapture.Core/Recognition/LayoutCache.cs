using System.Security.Cryptography;
using System.Text;

namespace EwCapture.Core.Recognition;

/// <summary>
/// The layouts kept on this PC, and the server's ETag for them, so an hourly check that finds nothing new downloads
/// nothing. The ETag covers more than the layouts' own version (gems, item texts), so it's kept as the server gave it,
/// with a hash of the file it belongs to: another scanner version can replace the file and know nothing of the ETag,
/// and an ETag sent for other content would keep the wrong layouts for good.
/// </summary>
public sealed class LayoutCache(string file)
{
    string TagFile => Path.ChangeExtension(file, ".etag");

    /// <summary>The kept layouts and their ETag (null when it isn't known to be theirs), or null when there are none.</summary>
    public (LayoutSet Set, string? ETag)? Load()
    {
        if (!File.Exists(file)) return null;
        var json = File.ReadAllText(file);
        return (LayoutSet.Parse(json), ReadTag() is [var hash, var tag] && hash == Hash(json) ? tag : null);
    }

    public void Save(string json, string? etag)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, json);
        if (string.IsNullOrEmpty(etag)) File.Delete(TagFile);
        else File.WriteAllText(TagFile, $"{Hash(json)}\n{etag}");
    }

    // Without a readable ETag the layouts are only downloaded once more.
    string[]? ReadTag()
    {
        try { return File.Exists(TagFile) ? File.ReadAllText(TagFile).Split('\n') : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string Hash(string json) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
}
