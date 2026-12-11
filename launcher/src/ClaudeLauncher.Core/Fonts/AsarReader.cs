using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeLauncher.Core.Fonts;

/// <summary>Read-only access to files inside an Electron <c>app.asar</c> archive.
/// Layout: uint32 LE (4, headerSize, headerSize-4, jsonLen), the JSON header at byte 16,
/// file data starting at <c>8 + headerSize</c>; entries are <c>{"size":N,"offset":"&lt;string&gt;"}</c>
/// nested under <c>"files"</c>. Files flagged <c>"unpacked"</c> live in <c>&lt;asar&gt;.unpacked\</c>.</summary>
public static class AsarReader
{
    private const int MaxHeaderBytes = 64 * 1024 * 1024;

    private sealed record Entry(string Name, string RelPath, long Size, long Offset, bool Unpacked);

    /// <summary>Distinct file names (not paths) anywhere in the archive matching <paramref name="fileNameRegex"/>, in archive order.</summary>
    public static IReadOnlyList<string> List(string asarPath, string fileNameRegex)
    {
        var rx = new Regex(fileNameRegex, RegexOptions.CultureInvariant);
        return Entries(asarPath, out _).Where(e => rx.IsMatch(e.Name)).Select(e => e.Name).Distinct().ToList();
    }

    /// <summary>Bytes of the first file named <paramref name="fileName"/> (searched recursively).</summary>
    public static byte[] Read(string asarPath, string fileName)
    {
        var entry = Entries(asarPath, out var dataBase).FirstOrDefault(e => e.Name == fileName)
                    ?? throw new FileNotFoundException($"'{fileName}' not found in asar", fileName);
        if (entry.Unpacked)
            return File.ReadAllBytes(Path.Combine(asarPath + ".unpacked", entry.RelPath));

        using var fs = new FileStream(asarPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (entry.Size < 0 || entry.Size > int.MaxValue || dataBase + entry.Offset + entry.Size > fs.Length)
            throw new InvalidDataException($"asar entry '{fileName}' is out of range");
        var buf = new byte[entry.Size];
        fs.Seek(dataBase + entry.Offset, SeekOrigin.Begin);
        fs.ReadExactly(buf);
        return buf;
    }

    private static List<Entry> Entries(string asarPath, out long dataBase)
    {
        string json;
        using (var fs = new FileStream(asarPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var head = new byte[16];
            if (fs.Read(head, 0, 16) != 16) throw new InvalidDataException("asar header too short");
            var first = BitConverter.ToUInt32(head, 0);
            var headerSize = BitConverter.ToUInt32(head, 4);
            var jsonLen = BitConverter.ToUInt32(head, 12);
            if (first != 4 || jsonLen == 0 || jsonLen > MaxHeaderBytes || jsonLen + 8 > headerSize || 8L + headerSize > fs.Length)
                throw new InvalidDataException("not an asar archive");
            var jb = new byte[jsonLen];
            fs.ReadExactly(jb);
            json = Encoding.UTF8.GetString(jb);
            dataBase = 8L + headerSize;
        }

        var list = new List<Entry>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("files", out var files)) throw new InvalidDataException("asar header has no files");
            Walk(files, "", list);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("asar header is not valid JSON", ex);
        }
        return list;
    }

    private static void Walk(JsonElement files, string prefix, List<Entry> list)
    {
        if (files.ValueKind != JsonValueKind.Object) return;
        foreach (var p in files.EnumerateObject())
        {
            var rel = prefix.Length == 0 ? p.Name : prefix + Path.DirectorySeparatorChar + p.Name;
            var v = p.Value;
            if (v.ValueKind != JsonValueKind.Object) continue;
            if (v.TryGetProperty("files", out var sub)) { Walk(sub, rel, list); continue; }
            if (!v.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number) continue; // links etc.
            var unpacked = v.TryGetProperty("unpacked", out var u) && u.ValueKind == JsonValueKind.True;
            long offset = 0;
            if (v.TryGetProperty("offset", out var off))
            {
                if (off.ValueKind == JsonValueKind.String) offset = long.Parse(off.GetString()!);
                else if (off.ValueKind == JsonValueKind.Number) offset = off.GetInt64();
            }
            else if (!unpacked) continue;
            list.Add(new Entry(p.Name, rel, size.GetInt64(), offset, unpacked));
        }
    }
}
