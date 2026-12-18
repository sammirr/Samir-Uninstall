using System.IO;
using System.Text;

namespace SamirUninstaller.Services;

/// <summary>
/// Recognizes installers built with common tools by their binary signature:
///   • WiX Burn bundles — a PE section named ".wixburn"
///   • NSIS — "NullsoftInst" at the start of the data appended after the PE image
///   • Inno Setup — "Inno Setup" / "rDlPtS" marker in the appended data
/// Only headers and a small part of the file are read.
/// </summary>
public static class PeInspector
{
    public static bool IsInstallerBinary(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return IsInstallerBinary(fs);
        }
        catch { return false; }
    }

    public static bool IsInstallerBinary(Stream fs)
    {
        try
        {
            if (fs.Length < 0x200) return false;
            using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);

            fs.Position = 0;
            if (br.ReadUInt16() != 0x5A4D) return false;          // "MZ"
            fs.Position = 0x3C;
            int peOffset = br.ReadInt32();
            if (peOffset <= 0 || peOffset > fs.Length - 24) return false;

            fs.Position = peOffset;
            if (br.ReadUInt32() != 0x00004550) return false;      // "PE\0\0"
            br.ReadUInt16();                                     // machine
            int sections = br.ReadUInt16();
            br.ReadBytes(12);                                    // timestamp, symbols
            int optSize = br.ReadUInt16();
            br.ReadUInt16();                                     // characteristics
            if (sections <= 0 || sections > 96) return false;

            long sectionTable = fs.Position + optSize;
            long endOfImage = 0;
            for (int i = 0; i < sections; i++)
            {
                fs.Position = sectionTable + i * 40;
                var name = Encoding.ASCII.GetString(br.ReadBytes(8)).TrimEnd('\0');
                if (name.Equals(".wixburn", StringComparison.Ordinal)) return true;
                br.ReadUInt32();                                 // virtual size
                br.ReadUInt32();                                 // virtual address
                uint rawSize = br.ReadUInt32();
                uint rawPtr = br.ReadUInt32();
                endOfImage = Math.Max(endOfImage, (long)rawPtr + rawSize);
            }

            // Data appended after the image ("overlay")
            if (endOfImage <= 0 || endOfImage >= fs.Length) return false;
            fs.Position = endOfImage;
            var head = br.ReadBytes((int)Math.Min(4096, fs.Length - endOfImage));
            var text = Encoding.ASCII.GetString(head);
            return text.Contains("NullsoftInst", StringComparison.Ordinal) ||
                   text.Contains("Inno Setup", StringComparison.Ordinal) ||
                   text.Contains("rDlPtS", StringComparison.Ordinal);
        }
        catch { return false; }
    }
}
