using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LockedInSetup
{
    // Use the Windows compression API in buffer mode. Each block is independent,
    // so Setup never needs a copy of the entire app in memory.
    public static class Payload
    {
        const uint Lzms = 5;
        const int Block = 8 * 1024 * 1024, PackedLimit = Block + 1024 * 1024;
        const long MaxApp = 384L * 1024 * 1024;
#if PACK
        [DllImport("cabinet.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CreateCompressor(uint algorithm, IntPtr alloc, out IntPtr compressor);
        [DllImport("cabinet.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool SetCompressorInformation(IntPtr handle, uint key, ref int size, long bytes);
        [DllImport("cabinet.dll", SetLastError = true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool Compress(IntPtr handle, byte[] input, long count, byte[] output, long capacity, out long written);
        [DllImport("cabinet.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CloseCompressor(IntPtr handle);

        public static void Pack(Stream input, Stream output)
        {
            if (IntPtr.Size != 8 || input.Length <= 0 || input.Length > MaxApp)
                throw new InvalidDataException();
            IntPtr handle;
            if (!CreateCompressor(Lzms, IntPtr.Zero, out handle))
                throw new System.ComponentModel.Win32Exception();
            try
            {
                int size = Block;
                if (!SetCompressorInformation(handle, 1, ref size, sizeof(int)))
                    throw new System.ComponentModel.Win32Exception();
                var raw = new byte[Block];
                var packed = new byte[PackedLimit];
                using (var writer = new BinaryWriter(output, System.Text.Encoding.UTF8, true))
                {
                    writer.Write(input.Length);
                    int n;
                    while ((n = input.Read(raw, 0, raw.Length)) > 0)
                    {
                        long length;
                        if (!Compress(handle, raw, n, packed, packed.Length, out length))
                            throw new System.ComponentModel.Win32Exception();
                        writer.Write(n);
                        writer.Write(checked((int)length));
                        writer.Write(packed, 0, (int)length);
                    }
                }
            }
            finally { CloseCompressor(handle); }
        }
#else
        [DllImport("cabinet.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CreateDecompressor(uint algorithm, IntPtr alloc, out IntPtr decompressor);
        [DllImport("cabinet.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool Decompress(IntPtr handle, byte[] input, long count, byte[] output, long capacity, out long written);
        [DllImport("cabinet.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CloseDecompressor(IntPtr handle);

        internal static void Extract(Stream input, Stream output)
        {
            using (var reader = new BinaryReader(input, System.Text.Encoding.UTF8, true))
            {
                long left = reader.ReadInt64();
                IntPtr handle;
                if (IntPtr.Size != 8 || left <= 0 || left > MaxApp || !CreateDecompressor(Lzms, IntPtr.Zero, out handle))
                    throw new InvalidDataException();
                try
                {
                    var raw = new byte[Block];
                    var packed = new byte[PackedLimit];
                    while (left > 0)
                    {
                        int count = reader.ReadInt32(), length = reader.ReadInt32();
                        if (count <= 0 || count > Block || count > left || length <= 0 || length > PackedLimit)
                            throw new InvalidDataException();
                        int offset = 0;
                        while (offset < length)
                        {
                            int n = reader.Read(packed, offset, length - offset);
                            if (n == 0) throw new EndOfStreamException();
                            offset += n;
                        }
                        long written;
                        if (!Decompress(handle, packed, length, raw, count, out written) || written != count)
                            throw new InvalidDataException();
                        output.Write(raw, 0, count);
                        left -= count;
                    }
                    if (input.ReadByte() != -1) throw new InvalidDataException();
                }
                finally { CloseDecompressor(handle); }
            }
        }
#endif
    }
}
