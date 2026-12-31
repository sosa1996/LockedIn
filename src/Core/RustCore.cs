using System.Buffers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace LockedIn;

// All unmanaged access is confined to this bridge. Buffers belong to C# and are
// pinned only for the duration of each synchronous call. The module is never unloaded
// while its function pointers might be in use on a background thread.
internal static unsafe class RustCore
{
    internal enum TextMode : uint
    {
        Header, Preview, Html, Literal
    }
    const string FileName = "lockedin_core.dll";
    static readonly delegate* unmanaged[Cdecl]<uint, char*, nuint, char*, nuint, int> Normalize;
    static readonly delegate* unmanaged[Cdecl]<ulong*, nuint, nuint, nuint, nuint, byte*, nuint, int> Inventory;
    static readonly delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, uint, uint, uint> WebP;
    internal static bool Enabled
    {
        get;
    }

    static RustCore()
    {
        if (AppContext.TryGetSwitch("LockedIn.ManagedOnly", out bool disabled) && disabled)
            return;
        string? digest = typeof(RustCore).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "RustCoreSha256")?.Value;
        if (digest?.Length != 64)
            return;
        // The single-file host extracts native libraries to its own search directory.
        // Do not probe arbitrary PATH locations or the current working directory.
        string dirs = AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "";
        foreach (string dir in dirs.Split(IOPath.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(AppContext.BaseDirectory).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            nint module = 0;
            try
            {
                if (!IOPath.IsPathFullyQualified(dir) || !char.IsAsciiLetter(dir[0]) || dir[1] != ':')
                    continue;
                string path = IOPath.Combine(dir, FileName);
                if (!File.Exists(path))
                    continue;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > 16_777_216 || Convert.ToHexString(SHA256.HashData(stream)) != digest)
                    continue;
                module = NativeLibrary.Load(path);
                var version = (delegate* unmanaged[Cdecl]<uint>)NativeLibrary.GetExport(module, "lockedin_abi");
                if (version() != 2)
                    continue;
                var normalize = NativeLibrary.GetExport(module, "lockedin_text");
                var inventory = NativeLibrary.GetExport(module, "lockedin_inventory");
                var webp = NativeLibrary.GetExport(module, "lockedin_webp");
                Normalize = (delegate* unmanaged[Cdecl]<uint, char*, nuint, char*, nuint, int>)normalize;
                Inventory = (delegate* unmanaged[Cdecl]<ulong*, nuint, nuint, nuint, nuint, byte*, nuint, int>)inventory;
                WebP = (delegate* unmanaged[Cdecl]<byte*, nuint, byte*, nuint, uint, uint, uint>)webp;
                Enabled = true;
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException
                or DllNotFoundException or EntryPointNotFoundException or ArgumentException)
            {
                // A damaged or missing optional library must never block offline mail.
            }
            finally { if (!Enabled && module != 0) NativeLibrary.Free(module); }
        }
    }

    internal static (int Width, int Height) WebPSize(byte[] source)
    {
        if (!Enabled) return default;
        fixed (byte* src = source)
        {
            uint size = WebP(src, (nuint)source.Length, null, 0, 0, 0);
            return ((int)(size >> 16), (int)(size & 0xffff));
        }
    }

    internal static byte[]? WebPPixels(byte[] source, int width, int height)
    {
        if (!Enabled || width < 1 || height < 1 || (long)width * height > 1_600_000) return null;
        var pixels = new byte[width * height * 4];
        fixed (byte* src = source)
        fixed (byte* dst = pixels)
            return WebP(src, (nuint)source.Length, dst, (nuint)pixels.Length, (uint)width, (uint)height) == 1 ? pixels : null;
    }

    // Null signals fallback to the managed implementation. String length is measured
    // in UTF-16 units throughout, including the 720-unit preview input limit.
    internal static string? Text(string input, int length, TextMode mode)
    {
        if (!Enabled || (uint)length > (uint)input.Length || length > 2_000_000)
            return null;
        if (length == 0)
            return "";
        char[]? rented = null;
        Span<char> output = length <= 768 ? stackalloc char[length] :
            (rented = ArrayPool<char>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            int count;
            fixed (char* src = input)
            fixed (char* dst = output)
                count = Normalize((uint)mode, src, (nuint)length, dst, (nuint)length);
            if ((uint)count > (uint)length)
                return null;
            var result = output[..count];
            if (mode is TextMode.Header or TextMode.Preview)
                result = result.Trim();
            // HTML and literal text may change without shrinking (e.g. one tab).
            if (result.Length == input.Length && (mode == TextMode.Header || result.SequenceEqual(input)))
                return input;
            return new string(result);
        }
        finally
        {
            if (rented != null)
                ArrayPool<char>.Shared.Return(rented, clearArray: true);
        }
    }

    internal static bool TryInventory(ulong[] scratch, int local, int server, int unread, byte[] plan)
    {
        if (!Enabled || (uint)local > scratch.Length || (uint)server > scratch.Length - local ||
            (uint)unread > scratch.Length - local - server || plan.Length != local + server || plan.Length == 0)
            return false;
        fixed (ulong* pairs = scratch)
        fixed (byte* dst = plan)
            return Inventory(pairs, (nuint)scratch.Length, (nuint)local, (nuint)server, (nuint)unread, dst, (nuint)plan.Length) == 1;
    }
}
