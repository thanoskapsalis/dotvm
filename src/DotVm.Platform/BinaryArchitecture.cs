using System.Buffers.Binary;

namespace DotVm.Platform;

/// <summary>Reads the CPU architecture from an executable header (ELF, Mach-O or PE).</summary>
internal static class BinaryArchitecture
{
    public static string Detect(string executablePath)
    {
        try
        {
            using var stream = new FileStream(executablePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[64];
            var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
            if (read < 20)
            {
                return "unknown";
            }

            // ELF
            if (header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F')
            {
                var machine = BinaryPrimitives.ReadUInt16LittleEndian(header[18..]);
                return machine switch
                {
                    0x3E => "x64",
                    0xB7 => "arm64",
                    0x03 => "x86",
                    0x28 => "arm",
                    _ => "unknown",
                };
            }

            // Mach-O 64-bit (little endian magic 0xFEEDFACF)
            if (BinaryPrimitives.ReadUInt32LittleEndian(header) == 0xFEEDFACF)
            {
                var cpu = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
                return cpu switch
                {
                    0x01000007 => "x64",
                    0x0100000C => "arm64",
                    _ => "unknown",
                };
            }

            // PE: "MZ" then e_lfanew at 0x3C → "PE\0\0" + machine
            if (header[0] == (byte)'M' && header[1] == (byte)'Z' && read >= 0x40)
            {
                var peOffset = BinaryPrimitives.ReadInt32LittleEndian(header[0x3C..]);
                stream.Seek(peOffset + 4, SeekOrigin.Begin);
                Span<byte> machine = stackalloc byte[2];
                if (stream.ReadAtLeast(machine, 2, throwOnEndOfStream: false) == 2)
                {
                    return BinaryPrimitives.ReadUInt16LittleEndian(machine) switch
                    {
                        0x8664 => "x64",
                        0xAA64 => "arm64",
                        0x014C => "x86",
                        _ => "unknown",
                    };
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return "unknown";
    }
}
