using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AICleaner;

internal static class SafeFileHandleOpsChecks
{
    internal static void Run(string sandbox, Action<string, bool> assert)
    {
        string root = Directory.CreateDirectory(Path.Combine(sandbox, "file-handle-fixture")).FullName;
        string file = Path.Combine(root, "ordinary.tmp");
        File.WriteAllText(file, "synthetic cache data");
        var cutoff = DateTime.UtcNow.AddDays(-3);
        File.SetLastWriteTimeUtc(file, cutoff.AddDays(-2));

        bool captured = SafeFileHandleOps.TryCapture(root, file, out var fresh, out var error);
        assert("handle_regular_metadata" + (captured ? "" : "_" + error), captured && fresh != null && fresh.Length == 20);
        if (!captured || fresh == null) return;
        assert("handle_new_creation_preserved",
            !fresh.IsOldEnough(cutoff) && !SafeFileHandleOps.TryDelete(root, fresh, cutoff, out _) && File.Exists(file));
        assert("handle_regular_directory_identity",
            SafeFileHandleOps.TryCaptureDirectory(root, root, out var first, out _) &&
            SafeFileHandleOps.TryCaptureDirectory(root, root, out var second, out _) &&
            first == second && first!.IsDirectory);
        assert("handle_policy_missing_local_child",
            SafeFileHandleOps.TryValidatePolicyPaths(new[] { Path.Combine(root, "future") }, out _));
        assert("handle_rejects_ambiguous_input",
            !SafeFileHandleOps.TryValidatePolicyPaths(new[] { Path.Combine(root, "ambiguous.") }, out _) &&
            !SafeFileHandleOps.TryValidatePolicyPaths(new[] { Path.Combine(root, "con.txt") }, out _));
        assert("handle_volume_mapping_filter", SafeFileHandleOps.IsDirectVolumeDevice(@"\Device\HarddiskVolume1") &&
            !SafeFileHandleOps.IsDirectVolumeDevice(@"\??\C:\example") && !SafeFileHandleOps.IsDirectVolumeDevice(@"\Device\LanmanRedirector"));
        assert("handle_prefixed_or_trailing_space_path_rejected",
            !SafeFileHandleOps.TryCapture(root, @"\\?\" + file, out _, out _) &&
            !SafeFileHandleOps.TryCapture(root, file + " ", out _, out _));
        assert("handle_no_recall_attribute_filter",
            SafeFileHandleOps.IsPlaceholder(0x1000) && SafeFileHandleOps.IsPlaceholder(0x00040000) &&
            SafeFileHandleOps.IsPlaceholder(0x00400000) && !SafeFileHandleOps.IsPlaceholder(0x20));

        string deep = root;
        while (deep.Length < 270) deep = Path.Combine(deep, "long-path-metadata");
        Directory.CreateDirectory(deep);
        string deepFile = Path.Combine(deep, "fixture.tmp");
        File.WriteAllText(deepFile, "long path");
        assert("handle_long_path_metadata", SafeFileHandleOps.TryCapture(root, deepFile, out var longEntry, out _) &&
            longEntry!.FullPath == deepFile);
        var shellName = new StringBuilder(deepFile.Length + 16);
        uint shortLength = GetShortPathNameW(@"\\?\" + deepFile, shellName, (uint)shellName.Capacity);
        string actualName = shellName.ToString();
        if (actualName.StartsWith(@"\\?\", StringComparison.Ordinal)) actualName = actualName[4..];
        assert("v35_long_shell_path_remains_bound_to_exact_file", shortLength > 0 && shortLength < shellName.Capacity &&
            SafeRecycleBin.MatchesShellPath(deepFile, actualName) &&
            !SafeRecycleBin.MatchesShellPath(Path.Combine(deep, "different.tmp"), actualName));

        string original = Path.Combine(root, "shared.bin");
        string secondName = Path.Combine(root, "shared-copy.bin");
        File.WriteAllText(original, "fixture");
        assert("handle_shared_ntfs_file_excluded", CreateHardLinkW(secondName, original, IntPtr.Zero) &&
            !SafeFileHandleOps.TryCapture(root, original, out _, out var hardlinkReason) &&
            hardlinkReason == "SkippedHardlink" && File.Exists(original) && File.Exists(secondName));

        File.SetCreationTimeUtc(file, cutoff.AddDays(-3));
        bool capturedOld = SafeFileHandleOps.TryCapture(root, file, out var old, out _);
        assert("handle_confirmed_file_ages", capturedOld && old!.IsOldEnough(cutoff));
        if (!capturedOld || old == null) return;
        File.AppendAllText(file, " more");
        assert("handle_changed_fixture_preserved",
            !SafeFileHandleOps.TryDelete(root, old, cutoff, out _) && File.Exists(file));
        File.SetLastWriteTimeUtc(file, cutoff.AddDays(-1));
        bool ready = SafeFileHandleOps.TryCapture(root, file, out var confirmed, out _);
        bool deleted = ready && confirmed != null && SafeFileHandleOps.TryDelete(root, confirmed, cutoff, out error);
        assert("handle_aged_fixture_deleted" + (deleted ? "" : "_" + error), deleted && !File.Exists(file));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetShortPathNameW(string path, StringBuilder output, uint capacity);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string newName, string existingName, IntPtr security);
}
