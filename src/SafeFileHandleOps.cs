using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AICleaner;

internal sealed record SafeFileSnapshot
{
    internal SafeFileSnapshot(string root, string path, string identity, bool directory, long length, DateTime created, DateTime modified)
    {
        AuthorizedRoot = root;
        FullPath = path;
        Identity = identity;
        IsDirectory = directory;
        Length = length;
        CreationTimeUtc = created;
        LastWriteTimeUtc = modified;
    }

    public string AuthorizedRoot { get; }
    public string FullPath { get; }
    public string Identity { get; }
    public bool IsDirectory { get; }
    public long Length { get; }
    public DateTime CreationTimeUtc { get; }
    public DateTime LastWriteTimeUtc { get; }
    public bool IsOldEnough(DateTime cutoffUtc) => CreationTimeUtc <= cutoffUtc && LastWriteTimeUtc <= cutoffUtc;
}

/// <summary>Opens each name relative to its verified parent. Mutations apply only to an already-open leaf.</summary>
internal static class SafeFileHandleOps
{
    private const uint ReadAttributes = 0x80, DeleteAccess = 0x10000;
    private const uint OpenReparsePoint = 0x00200000, OpenNoRecall = 0x00400000;
    private const uint DirectoryAttribute = 0x10, ReadOnlyAttribute = 1;
    private const uint PlaceholderAttributes = 0x1000 | 0x00040000 | 0x00400000;
    private static readonly StringComparison PathComparison = StringComparison.OrdinalIgnoreCase;

    internal static bool IsPlaceholder(uint attributes) => (attributes & PlaceholderAttributes) != 0;

    private enum Leaf { File, Directory, PolicyPath }

    private sealed class Lease : IDisposable
    {
        public readonly List<SafeFileHandle> Handles = new();
        public SafeFileHandle Current => Handles[^1];
        public void Dispose()
        {
            for (int i = Handles.Count - 1; i >= 0; i--) Handles[i].Dispose();
        }
    }

    public static bool TryCapture(string authorizedRoot, string filePath, out SafeFileSnapshot? snapshot, out string reason)
    {
        using var lease = new Lease();
        return Walk(authorizedRoot, filePath, Leaf.File, false, lease, out snapshot, out reason);
    }

    public static bool TryCaptureDirectory(string authorizedRoot, string directoryPath, out SafeFileSnapshot? snapshot, out string reason)
    {
        using var lease = new Lease();
        return Walk(authorizedRoot, directoryPath, Leaf.Directory, false, lease, out snapshot, out reason);
    }

    public static bool TryOpenDirectory(string authorizedRoot, string directoryPath, out IDisposable? lease, out string reason)
    {
        var held = new Lease();
        if (Walk(authorizedRoot, directoryPath, Leaf.Directory, false, held, out _, out reason))
        {
            lease = held;
            return true;
        }
        held.Dispose();
        lease = null;
        return false;
    }

    public static bool TryValidatePolicyPaths(IEnumerable<string> paths, out string reason)
    {
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using var lease = new Lease();
            if (!Walk(path, path, Leaf.PolicyPath, false, lease, out _, out reason)) return false;
        }
        reason = "";
        return true;
    }

    public static bool TryDelete(string authorizedRoot, SafeFileSnapshot snapshot, DateTime cutoffUtc, out string reason)
    {
        try { _ = SettingsStore.GetCleanupPolicyRevision(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Reject("PolicyUnavailable", out reason);
        }
        return TryDeleteValidated(authorizedRoot, snapshot, cutoffUtc, out reason);
    }

    // The execution loop has just validated the current policy revision and all of its configured paths.
    internal static bool TryDeleteValidated(string authorizedRoot, SafeFileSnapshot snapshot, DateTime cutoffUtc, out string reason)
    {
        if (snapshot.IsDirectory || !snapshot.IsOldEnough(cutoffUtc)) return Reject("RecentOrNotRegularFile", out reason);
        using var lease = new Lease();
        if (!Walk(authorizedRoot, snapshot.FullPath, Leaf.File, true, lease, out var live, out reason)) return false;
        if (snapshot != live) return Reject("SkippedPlanDrift", out reason);
        // FILE_DISPOSITION_INFO_EX :: FILE_DISPOSITION_DELETE. Never clear attributes or retry by pathname.
        uint disposition = 1;
        if (!SetFileInformationByHandle(lease.Current, 21, ref disposition, sizeof(uint)))
            return Reject("DispositionRejected:" + Marshal.GetLastWin32Error(), out reason);
        return true;
    }

    private static bool Walk(string rawRoot, string rawPath, Leaf kind, bool delete, Lease lease,
        out SafeFileSnapshot? snapshot, out string reason)
    {
        snapshot = null;
        if (!TryLocalPath(rawRoot, out var root) || !TryLocalPath(rawPath, out var path) ||
            !(path.StartsWith(root + "\\", PathComparison) || (kind != Leaf.File && path.Equals(root, PathComparison))))
            return Reject("OutsideAuthorizedRoot", out reason);
        var drive = path[..3];
        // A SUBST mapping points at an object-manager path such as \??\C:\folder, not a direct volume device.
        var device = new StringBuilder(1024);
        if (GetDriveTypeW(drive) != 3 || QueryDosDeviceW(drive[..2], device, device.Capacity) == 0 ||
            !IsDirectVolumeDevice(device.ToString()))
            return Reject("UnsupportedVolume", out reason);
        var rootHandle = CreateFileW(@"\\?\" + drive, ReadAttributes, 1, IntPtr.Zero, 3,
            0x02000000 | OpenReparsePoint | 0x00100000, IntPtr.Zero); // Win32 OPEN_NO_RECALL differs from NT FILE_OPEN_NO_RECALL.
        lease.Handles.Add(rootHandle);
        if (rootHandle.IsInvalid) return Reject("VolumeOpen:" + Marshal.GetLastWin32Error(), out reason);
        var fs = new StringBuilder(32);
        if (!GetVolumeInformationByHandleW(rootHandle, null, 0, out _, out _, out _, fs, fs.Capacity) ||
            !fs.ToString().Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            return Reject("UnsupportedFileSystem", out reason);
        if (!HasUniqueDrivePath(drive)) return Reject("AmbiguousVolumeMount", out reason);

        string[] parts = path[3..].Split('\\');
        string current = drive;
        var identity = new StringBuilder();
        for (int i = -1; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            if (i >= 0)
            {
                current = Path.Combine(current, parts[i]);
                int err = OpenChild(lease.Current, parts[i], delete && last, last && kind != Leaf.Directory, out var child);
                lease.Handles.Add(child);
                if (err != 0)
                {
                    if (kind == Leaf.PolicyPath && (err == 2 || err == 3) && !parts.Skip(i).Any(p => p.Contains('~')))
                    {
                        reason = "";
                        return true; // Input syntax and all existing parents have already passed.
                    }
                    return Reject("HandleOpen:" + err, out reason);
                }
            }
            var handle = lease.Current;
            if (!GetFileInformationByHandle(handle, out var meta) || !ReadFileId(handle, 18, out var id, 24))
                return Reject("MetadataUnavailable", out reason);
            if (IsPlaceholder(meta.Attributes)) return Reject("SkippedCloudPlaceholder", out reason);
            if ((meta.Attributes & 0x400) != 0) return Reject("SkippedReparsePoint", out reason);
            if ((meta.Attributes & 0x40) != 0 || (id.Low == 0 && id.High == 0))
                return Reject("UnsupportedFileIdentity", out reason);
            bool directory = (meta.Attributes & DirectoryAttribute) != 0;
            if ((!last && !directory) || (last && kind != Leaf.PolicyPath && directory != (kind == Leaf.Directory)))
                return Reject("UnexpectedFileType", out reason);
            if (directory && (!ReadCaseFlags(handle, 23, out uint flags, sizeof(uint)) || flags != 0))
                return Reject("UnsupportedDirectoryCaseMode", out reason);
            if (!directory && meta.Links != 1) return Reject("SkippedHardlink", out reason);
            if (!directory && kind != Leaf.PolicyPath && (meta.Attributes & ReadOnlyAttribute) != 0)
                return Reject("SkippedReadOnly", out reason);
            if (!MatchesFinalPath(handle, current)) return Reject("PathAlias", out reason);
            identity.Append($"{id.Volume:X16}{id.High:X16}{id.Low:X16}/");
            if (!last) continue;
            if (kind != Leaf.PolicyPath && (directory
                ? SafetyGuard.IsProtectedForTraversal(current) : SafetyGuard.IsProtectedForDelete(current)))
                return Reject("ProtectedPath", out reason);
            long length = directory ? 0 : ((long)meta.SizeHigh << 32) | meta.SizeLow;
            if (!TryTime(meta.Created, out var created) || !TryTime(meta.Modified, out var modified) || length < 0)
                return Reject("MetadataUnavailable", out reason);
            snapshot = new SafeFileSnapshot(root, current, identity.ToString(), directory, length, created, modified);
        }
        reason = "";
        return true;
    }

    private static bool TryLocalPath(string raw, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string p = raw.TrimEnd('\\');
        if (p.Length <= 3 || !char.IsAsciiLetter(p[0]) || p[1] != ':' || p[2] != '\\') return false;
        foreach (string part in p[3..].Split('\\'))
        {
            if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || IsDosDeviceName(part)) return false;
        }
        path = char.ToUpperInvariant(p[0]) + p[1..];
        return true;
    }

    private static bool IsDosDeviceName(string component)
    {
        int dot = component.IndexOf('.');
        string stem = (dot < 0 ? component : component[..dot]).TrimEnd(' ').ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$" ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
             "0123456789¹²³".Contains(stem[3]));
    }

    internal static bool IsDirectVolumeDevice(string name)
    {
        const string prefix = @"\Device\HarddiskVolume";
        return name.StartsWith(prefix, PathComparison) && name.Length > prefix.Length && name[prefix.Length..].All(char.IsAsciiDigit);
    }

    // Two mount names for the same volume make string-based protection lists ambiguous.
    private static bool HasUniqueDrivePath(string drive)
    {
        var volumeName = new StringBuilder(64);
        if (!GetVolumeNameForVolumeMountPointW(drive, volumeName, volumeName.Capacity)) return false;
        char[] names = new char[1024];
        if (!GetVolumePathNamesForVolumeNameW(volumeName.ToString(), names, names.Length, out uint length) ||
            length != drive.Length + 2) return false;
        return new string(names, 0, drive.Length).Equals(drive, PathComparison);
    }

    private static bool MatchesFinalPath(SafeFileHandle handle, string expected)
    {
        var output = new StringBuilder(Math.Max(512, expected.Length + 8));
        uint n = GetFinalPathNameByHandleW(handle, output, output.Capacity, 0);
        return n > 0 && n < output.Capacity &&
            output.ToString().TrimEnd('\\').Equals((@"\\?\" + expected).TrimEnd('\\'), PathComparison);
    }

    private static bool TryTime(FileTime t, out DateTime time)
    {
        long value = ((long)t.High << 32) | t.Low;
        if (value > 0 && value <= 2650467743999999999L)
        {
            time = DateTime.FromFileTimeUtc(value);
            return true;
        }
        time = default;
        return false;
    }

    private static bool Reject(string message, out string reason)
    {
        reason = message;
        return false;
    }

    // Relative NT opens never restart name resolution at a drive letter or at an independently resolved parent.
    private static int OpenChild(SafeFileHandle parent, string name, bool delete, bool sharedLeaf, out SafeFileHandle child)
    {
        if (name.Length > 255) { child = new SafeFileHandle(IntPtr.Zero, true); return 123; }
        IntPtr text = Marshal.StringToHGlobalUni(name);
        IntPtr nativeName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        try
        {
            ushort byteCount = (ushort)(name.Length * 2);
            Marshal.StructureToPtr(new UnicodeString { Length = byteCount, MaximumLength = byteCount, Buffer = text }, nativeName, false);
            var attr = new ObjectAttributes { Length = Marshal.SizeOf<ObjectAttributes>(), Root = parent.DangerousGetHandle(),
                Name = nativeName, Attributes = 0x40 }; // OBJ_CASE_INSENSITIVE, case-sensitive directories already excluded.
            uint share = delete ? 0u : sharedLeaf ? 7u : 1u;
            int status = NtCreateFile(out child, ReadAttributes | (delete ? DeleteAccess : 0u),
                ref attr, out _, IntPtr.Zero, 0, share, 1, OpenReparsePoint | OpenNoRecall, IntPtr.Zero, 0);
            GC.KeepAlive(parent);
            return status == 0 ? 0 : (int)RtlNtStatusToDosError(status);
        }
        finally
        {
            Marshal.FreeHGlobal(nativeName);
            Marshal.FreeHGlobal(text);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct FileTime { public uint Low, High; }
    [StructLayout(LayoutKind.Sequential)] private struct FileInfoNative
    {
        public uint Attributes;
        public FileTime Created, Accessed, Modified;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileId { public ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)] private struct UnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)] private struct ObjectAttributes
    {
        public int Length;
        public IntPtr Root, Name;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQoS;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoStatusBlock { public IntPtr Status, Information; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint sharing, IntPtr sa, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string name, StringBuilder path, int length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, StringBuilder? name, int nameLength,
        out uint serial, out uint maxComponent, out uint flags, StringBuilder fs, int fsLength);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volume, int capacity);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetVolumePathNamesForVolumeNameW(string volume, [Out] char[] names, int capacity, out uint used);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, int capacity, uint flags);
    [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoNative info);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadFileId(SafeFileHandle file, int kind, out FileId id, int length);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
    private static extern bool ReadCaseFlags(SafeFileHandle file, int kind, out uint flags, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref uint disposition, int length);
    [DllImport("ntdll.dll")] private static extern int NtCreateFile(out SafeFileHandle handle, uint access, ref ObjectAttributes attrs,
        out IoStatusBlock status, IntPtr allocation, uint fileAttributes, uint share, uint disposition, uint options, IntPtr ea, uint eaLength);
    [DllImport("ntdll.dll")] private static extern uint RtlNtStatusToDosError(int status);
}
