using System.IO;
using System.Runtime.InteropServices;

namespace ClaudeLauncher.Core.Fonts;

/// <summary>WOFF2 → OpenType/TrueType via DirectWrite (<c>IDWriteFactory5::UnpackFontFile</c>, Windows 10 1703+).
/// Calls go straight through the COM vtables; no custom WOFF2 decoder, no NuGet package.</summary>
public static unsafe class Woff2Unpacker
{
    private const int DWRITE_FACTORY_TYPE_ISOLATED = 1;
    private const int DWRITE_CONTAINER_TYPE_WOFF2 = 2;

    // IUnknown 0-2; IDWriteFactory 3-23; IDWriteFactory1 24-25; IDWriteFactory2 26-30;
    // IDWriteFactory3 31-39; IDWriteFactory4 40-42; IDWriteFactory5 43-47.
    private const int SlotAnalyzeContainerType = 46;
    private const int SlotUnpackFontFile = 47;
    // IDWriteFontFileStream: ReadFileFragment 3, ReleaseFileFragment 4, GetFileSize 5.
    private const int SlotReadFileFragment = 3;
    private const int SlotReleaseFileFragment = 4;
    private const int SlotGetFileSize = 5;

    private static readonly Guid IID_IDWriteFactory5 = new("958DB99A-BE2A-4F09-AF7D-65189803D1D3");

    [DllImport("dwrite.dll", ExactSpelling = true)]
    private static extern int DWriteCreateFactory(int factoryType, in Guid iid, out nint factory);

    /// <summary>Returns the TrueType/OpenType bytes. Throws <see cref="InvalidDataException"/> for data that
    /// is not WOFF2 or fails to unpack, <see cref="PlatformNotSupportedException"/> when DirectWrite lacks
    /// IDWriteFactory5.</summary>
    public static byte[] ToOpenType(byte[] woff2)
    {
        ArgumentNullException.ThrowIfNull(woff2);
        if (woff2.Length == 0) throw new InvalidDataException("empty font data");
        var factory = CreateFactory();
        nint stream = 0;
        try
        {
            var vt = *(void***)factory;
            int hr;
            fixed (byte* data = woff2)
            {
                var analyze = (delegate* unmanaged[Stdcall]<nint, void*, uint, int>)vt[SlotAnalyzeContainerType];
                var kind = analyze(factory, data, (uint)woff2.Length);
                if (kind != DWRITE_CONTAINER_TYPE_WOFF2) throw new InvalidDataException($"not WOFF2 (container type {kind})");
                var unpack = (delegate* unmanaged[Stdcall]<nint, int, void*, uint, nint*, int>)vt[SlotUnpackFontFile];
                hr = unpack(factory, DWRITE_CONTAINER_TYPE_WOFF2, data, (uint)woff2.Length, &stream);
            }
            if (hr < 0 || stream == 0) throw new InvalidDataException($"UnpackFontFile failed (0x{hr:X8})");
            return ReadAll(stream);
        }
        finally
        {
            if (stream != 0) Marshal.Release(stream);
            Marshal.Release(factory);
        }
    }

    /// <summary>DWRITE_CONTAINER_TYPE of the data (0 unknown, 1 WOFF, 2 WOFF2). Used to sanity-check the vtable slot.</summary>
    public static int AnalyzeContainerType(byte[] data)
    {
        if (data.Length == 0) return 0;
        var factory = CreateFactory();
        try
        {
            var vt = *(void***)factory;
            var analyze = (delegate* unmanaged[Stdcall]<nint, void*, uint, int>)vt[SlotAnalyzeContainerType];
            fixed (byte* p = data) return analyze(factory, p, (uint)data.Length);
        }
        finally { Marshal.Release(factory); }
    }

    private static nint CreateFactory()
    {
        // Isolated: no shared system font cache state is touched.
        var hr = DWriteCreateFactory(DWRITE_FACTORY_TYPE_ISOLATED, IID_IDWriteFactory5, out var factory);
        if (hr < 0 || factory == 0)
            throw new PlatformNotSupportedException($"DWriteCreateFactory(IDWriteFactory5) failed (0x{hr:X8})");
        return factory;
    }

    private static byte[] ReadAll(nint stream)
    {
        var vt = *(void***)stream;
        ulong size;
        var getSize = (delegate* unmanaged[Stdcall]<nint, ulong*, int>)vt[SlotGetFileSize];
        var hr = getSize(stream, &size);
        if (hr < 0) throw new InvalidDataException($"GetFileSize failed (0x{hr:X8})");
        if (size == 0 || size > 64UL * 1024 * 1024) throw new InvalidDataException($"unpacked font has bad size {size}");

        var result = new byte[size];
        void* start;
        void* context;
        var read = (delegate* unmanaged[Stdcall]<nint, void**, ulong, ulong, void**, int>)vt[SlotReadFileFragment];
        var release = (delegate* unmanaged[Stdcall]<nint, void*, void>)vt[SlotReleaseFileFragment];
        hr = read(stream, &start, 0, size, &context);
        if (hr < 0 || start == null) throw new InvalidDataException($"ReadFileFragment failed (0x{hr:X8})");
        try
        {
            new ReadOnlySpan<byte>(start, checked((int)size)).CopyTo(result);
        }
        finally { release(stream, context); }
        return result;
    }
}
