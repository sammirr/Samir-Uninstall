namespace UpRoot.Services;

/// <summary>One entry of the system handle table (SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX).</summary>
public readonly record struct HandleEntry(ulong Object, int Pid, ulong Handle, uint Access, ushort TypeIndex);

/// <summary>Pure parts of the lock finder (no Windows calls) — unit-tested.</summary>
public static class LockMath
{
    /// <summary>SYSTEM_HANDLE_INFORMATION_EX: 16-byte header (count, reserved), then 40-byte entries (x64).</summary>
    public const int HeaderSize = 16, EntrySize = 40;

    public static List<HandleEntry> ParseHandleTable(byte[] buf, int length)
    {
        var list = new List<HandleEntry>();
        if (length < HeaderSize) return list;
        ulong count = BitConverter.ToUInt64(buf, 0);
        ulong max = (ulong)((length - HeaderSize) / EntrySize);
        if (count > max) count = max;   // never read past what the kernel wrote
        for (ulong i = 0; i < count; i++)
        {
            int o = HeaderSize + (int)i * EntrySize;
            list.Add(new HandleEntry(
                Object: BitConverter.ToUInt64(buf, o),
                Pid: (int)BitConverter.ToUInt64(buf, o + 8),
                Handle: BitConverter.ToUInt64(buf, o + 16),
                Access: BitConverter.ToUInt32(buf, o + 24),
                TypeIndex: BitConverter.ToUInt16(buf, o + 30)));
        }
        return list;
    }

    /// <summary>
    /// Only SYNCHRONIZE: such a handle can't read, write or list anything, so it locks nothing — skipped.
    /// (Masks like 0x0012019F are NOT skipped: that is also an ordinary read/write file handle. Handles whose
    /// query blocks are caught by the time limit instead.)
    /// </summary>
    public static bool CannotLock(uint access) => access == 0x00100000;

    /// <summary>"\\?\C:\x" / "\\?\UNC\srv\share\x" (GetFinalPathNameByHandle) → "C:\x" / "\\srv\share\x".</summary>
    public static string CleanFinalPath(string p)
    {
        if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + p[8..];
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p[4..];
        return p;
    }

    private static string Trim(string p) => p.TrimEnd('\\', '/');

    /// <summary>
    /// Does an open path lock the target? A file: the same path. A folder: the folder itself or anything inside it.
    /// Comparison is case-insensitive; "C:\Kliplər2" is not inside "C:\Kliplər".
    /// </summary>
    /// <summary><see cref="Locks"/> for any spelling of the target (as given, or its final path).</summary>
    public static bool LocksAny(string openPath, IReadOnlyList<string> targetForms, bool targetIsFolder)
    {
        foreach (var t in targetForms) if (Locks(openPath, t, targetIsFolder)) return true;
        return false;
    }

    public static bool Locks(string openPath, string target, bool targetIsFolder)
    {
        var a = Trim(openPath); var t = Trim(target);
        if (a.Length == 0 || t.Length == 0) return false;
        if (a.Equals(t, StringComparison.OrdinalIgnoreCase)) return true;
        return targetIsFolder && a.Length > t.Length && a.StartsWith(t, StringComparison.OrdinalIgnoreCase) && a[t.Length] == '\\';
    }
}
