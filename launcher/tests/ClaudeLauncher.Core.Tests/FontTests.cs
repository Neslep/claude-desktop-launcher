using System.Text;
using ClaudeLauncher.Core.Fonts;
using ClaudeLauncher.Core.Logging;
using Xunit;
using Xunit.Abstractions;

namespace ClaudeLauncher.Core.Tests;

public class FontTests : IDisposable
{
    private readonly string _tmp;

    public FontTests()
    {
        _tmp = Path.Combine(Path.GetTempPath(), "cl-font-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tmp);
        Log.FilePath = Path.Combine(_tmp, "launcher.log");
    }

    public void Dispose()
    {
        try { Directory.Delete(_tmp, true); } catch { }
    }

    /// <summary>Builds a minimal asar: uint32 LE (4, headerSize, headerSize-4, jsonLen), JSON padded to 4, then data.</summary>
    internal static void WriteAsar(string path, string json, byte[] data)
    {
        var jsonBytes = Encoding.UTF8.GetBytes(json);
        var padded = (jsonBytes.Length + 3) & ~3;
        var headerSize = 8 + padded;
        using var fs = File.Create(path);
        using var w = new BinaryWriter(fs);
        w.Write(4u);
        w.Write((uint)headerSize);
        w.Write((uint)(headerSize - 4));
        w.Write((uint)jsonBytes.Length);
        w.Write(jsonBytes);
        w.Write(new byte[padded - jsonBytes.Length]);
        w.Write(data);
    }

    [Fact]
    public void Asar_ListAndRead()
    {
        var asar = Path.Combine(_tmp, "app.asar");
        const string json = "{\"files\":{\"a.txt\":{\"size\":3,\"offset\":\"0\"}," +
                            "\"dir\":{\"files\":{\"Font-X.woff2\":{\"size\":4,\"offset\":\"3\"}}}," +
                            "\"dir2\":{\"files\":{\"Font-X.woff2\":{\"size\":4,\"offset\":\"3\"}}}}}";
        WriteAsar(asar, json, new byte[] { 1, 2, 3, 9, 8, 7, 6 });

        Assert.Equal(new[] { "Font-X.woff2" }, AsarReader.List(asar, @"^Font-.*\.woff2$"));
        Assert.Equal(2, AsarReader.List(asar, ".").Count);
        Assert.Equal(new byte[] { 1, 2, 3 }, AsarReader.Read(asar, "a.txt"));
        Assert.Equal(new byte[] { 9, 8, 7, 6 }, AsarReader.Read(asar, "Font-X.woff2"));
        Assert.Throws<FileNotFoundException>(() => AsarReader.Read(asar, "missing.bin"));
    }

    [Fact]
    public void Asar_BadHeader_Throws()
    {
        var asar = Path.Combine(_tmp, "bad.asar");
        File.WriteAllBytes(asar, new byte[] { 1, 2, 3 });
        Assert.Throws<InvalidDataException>(() => AsarReader.List(asar, "."));
    }

    [Fact]
    public void Unpack_InvalidData_Throws()
    {
        var junk = Enumerable.Range(0, 256).Select(i => (byte)(i * 7)).ToArray();
        Assert.Throws<InvalidDataException>(() => Woff2Unpacker.ToOpenType(junk));
        Assert.Throws<InvalidDataException>(() => Woff2Unpacker.ToOpenType(Array.Empty<byte>()));
    }

    [Fact]
    public void Provider_NoPackage_ReturnsNulls()
    {
        var (sans, serif) = ClaudeFontProvider.Ensure(Path.Combine(_tmp, "fonts"), rootFolder: null);
        Assert.Null(sans);
        Assert.Null(serif);
    }

    [Fact]
    public void Provider_MissingAsar_ReturnsNulls()
    {
        var root = Path.Combine(_tmp, "Claude_1.2.3.4_x64__abc");
        Directory.CreateDirectory(root);
        var (sans, serif) = ClaudeFontProvider.Ensure(Path.Combine(_tmp, "fonts"), root);
        Assert.Null(sans);
        Assert.Null(serif);
    }

    [Fact]
    public void Provider_CacheHit_ReturnsExistingFiles()
    {
        var cache = Path.Combine(_tmp, "fonts");
        Directory.CreateDirectory(cache);
        var root = Path.Combine(_tmp, "Claude_1.2.3.4_x64__abc");
        Directory.CreateDirectory(Path.Combine(root, "app", "resources"));
        File.WriteAllBytes(Path.Combine(cache, "AnthropicSans-1.2.3.4.ttf"), new byte[] { 0, 1, 0, 0 });
        File.WriteAllBytes(Path.Combine(cache, "AnthropicSerif-1.2.3.4.ttf"), new byte[] { 0, 1, 0, 0 });
        var (sans, serif) = ClaudeFontProvider.Ensure(cache, root);
        Assert.Equal(Path.Combine(cache, "AnthropicSans-1.2.3.4.ttf"), sans);
        Assert.Equal(Path.Combine(cache, "AnthropicSerif-1.2.3.4.ttf"), serif);
    }

    [Fact]
    public void PackageVersion_ParsedFromFolderName()
    {
        Assert.Equal("19.9903.1.0", ClaudePackage.VersionOf(@"C:\Program Files\WindowsApps\Claude_19.9903.1.0_x64__pzs8sxrjxfjjc"));
        Assert.Null(ClaudePackage.VersionOf(@"C:\x\Other"));
    }
}

public class FontManualCheck
{
    private readonly ITestOutputHelper _out;
    public FontManualCheck(ITestOutputHelper output) => _out = output;

    /// <summary>Unpacks the real fonts from the installed Claude into a temp dir and opens them with WPF.</summary>
    [ManualFact, Trait("Category", "Manual")]
    public void Provider_RealClaude_ProducesLoadableTtf()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "cl-font-manual-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            Log.FilePath = Path.Combine(tmp, "launcher.log");
            var root = ClaudePackage.RootFolder();
            _out.WriteLine($"root={root}");
            Assert.NotNull(root);

            var asar = Path.Combine(root!, "app", "resources", "app.asar");
            var woff = AsarReader.Read(asar, AsarReader.List(asar, ClaudeFontProvider.SansPattern).First());
            Assert.Equal(2, Woff2Unpacker.AnalyzeContainerType(woff));

            var cache = Path.Combine(tmp, "fonts");
            var (sans, serif) = ClaudeFontProvider.Ensure(cache);
            Assert.NotNull(sans);
            Assert.NotNull(serif);
            foreach (var p in new[] { sans!, serif! })
            {
                var bytes = File.ReadAllBytes(p);
                Assert.Equal(new byte[] { 0, 1, 0, 0 }, bytes[..4]);
                string? family = null;
                bool resolves = false;
                var t = new Thread(() =>
                {
                    family = FontInfo.FamilyName(p);
                    resolves = family is not null && FontInfo.Resolves(p, family);
                });
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                t.Join();
                _out.WriteLine($"{Path.GetFileName(p)}: {bytes.Length} bytes family='{family}' resolves={resolves}");
                Assert.NotNull(family);
                Assert.True(resolves);
            }
            _out.WriteLine(File.ReadAllText(Log.FilePath));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }
}
