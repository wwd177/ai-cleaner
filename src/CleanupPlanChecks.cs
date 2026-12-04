using System.IO;

namespace AICleaner;

internal static class CleanupPlanChecks
{
    internal static void Run(string fixtureRoot, Action<string, bool> assert)
    {
        string root = Directory.CreateDirectory(Path.Combine(fixtureRoot, "frozen-plan")).FullName;
        using var settingsScope = SettingsStore.EnterIsolatedTestScope(Path.Combine(root, "policy.json"));
        var settings = new CleanerSettings();
        SettingsStore.Save(settings);
        var now = DateTime.UtcNow;
        var old = now.AddDays(-30);

        static void AgeFile(string path, DateTime timestamp)
        {
            File.SetCreationTimeUtc(path, timestamp);
            File.SetLastWriteTimeUtc(path, timestamp);
        }
        static void AgeDirectory(string path, DateTime timestamp)
        {
            Directory.SetCreationTimeUtc(path, timestamp);
            Directory.SetLastWriteTimeUtc(path, timestamp);
        }
        string cache = Directory.CreateDirectory(Path.Combine(root, "cache")).FullName;
        var item = new CleanCandidate { Path = cache, ActionType = CleanActionType.SweepExpiredFiles, MinAgeDays = 7 };
        string existing = Path.Combine(cache, "first.tmp");
        string recent = Path.Combine(cache, "fresh.tmp");
        File.WriteAllText(existing, "old");
        File.WriteAllText(recent, "fresh");
        AgeFile(existing, old);
        File.SetLastWriteTimeUtc(recent, old);
        string modified = Path.Combine(cache, "modified.tmp");
        File.WriteAllText(modified, "edited");
        File.SetCreationTimeUtc(modified, old);
        string sensitive = Path.Combine(cache, ".git");
        File.WriteAllText(sensitive, "repository marker");
        bool frozen = CleanupExecutionPlan.TryFreeze(item, settings, now, default, out var why);
        var firstPlan = item.ExecutionPlan;
        assert("v35_freeze_respects_creation_and_file_count", frozen && item.FileCount == 1 &&
            firstPlan!.Targets.Single().Path == existing);
        assert("v35_scan_skip_distribution", frozen && firstPlan!.ScanSkippedReasons.Count == 3 &&
            firstPlan.ScanSkippedReasons.GetValueOrDefault("SkippedRecentCreation") == 1 &&
            firstPlan.ScanSkippedReasons.GetValueOrDefault("SkippedRecentModification") == 1 &&
            firstPlan.ScanSkippedReasons.GetValueOrDefault("SkippedGitRepo") == 1);
        string later = Path.Combine(cache, "later.tmp");
        File.WriteAllText(later, "later");
        AgeFile(later, old);
        assert("v35_new_member_excluded_from_frozen_plan", firstPlan != null && firstPlan.Targets.All(x => x.Path != later));
        if (firstPlan != null)
        {
            var first = firstPlan.Targets[0];
            assert("v35_same_frozen_target_valid", firstPlan.TryValidateTarget(first, out why));
            File.AppendAllText(existing, "changed");
            assert("v35_changed_frozen_file_rejected", !firstPlan.TryValidateTarget(first, out why));
            bool restricted = CleanupExecutionPlan.TryRestrict(item, 7, _ => true, out why);
            assert("v35_restrict_does_not_expand_or_extend", restricted && item.ExecutionPlan!.Targets.Count == 1 &&
                item.ExecutionPlan.CapturedAtUtc == firstPlan.CapturedAtUtc && !firstPlan.TryValidateTarget(first, out _));
            settings.WhitelistedPaths.Add(Path.Combine(root, "retained"));
            SettingsStore.Save(settings);
            assert("v35_policy_revision_invalidates_plan", !CleanupExecutionPlan.TryValidate(item, out why));
        }
        bool expired = CleanupExecutionPlan.TryFreeze(item, settings, now.AddMinutes(-16), default, out why);
        assert("v35_expired_plan_rejected", expired && !CleanupExecutionPlan.TryValidate(item, out why));

        string tree = Directory.CreateDirectory(Path.Combine(root, "archive")).FullName;
        string sub = Directory.CreateDirectory(Path.Combine(tree, "files")).FullName;
        string keep = Path.Combine(sub, "result.txt");
        using (var sizedFile = File.Create(keep)) sizedFile.SetLength(201L * 1024 * 1024);
        AgeFile(keep, old); AgeDirectory(sub, old); AgeDirectory(tree, old);
        var whole = new CleanCandidate { Path = tree, ActionType = CleanActionType.RecycleDirectoryOrFile, MinAgeDays = 7 };
        bool initial = CleanupExecutionPlan.TryFreeze(whole, settings, now, default, out why);
        assert("v35_complete_tree_manifest", initial && whole.FileCount == 1 && whole.SizeBytes > 200L * 1024 * 1024 &&
            whole.ExecutionPlan!.TryValidateTarget(whole.ExecutionPlan.Targets[0], out why));
        var archive = whole.ExecutionPlan?.Targets[0];
        var archivedFile = archive?.Children.Single(x => !x.IsDirectory);
        assert("v35_recycle_leaf_bound_to_membership", initial &&
            whole.ExecutionPlan!.TryValidateRecycleFile(archive!, archivedFile!, out why) && firstPlan != null &&
            !whole.ExecutionPlan.TryValidateRecycleFile(archive!, firstPlan.Targets[0].Snapshot, out why));
        string marker = Path.Combine(sub, ".git");
        File.WriteAllText(marker, "gitdir: elsewhere");
        AgeFile(marker, old); AgeDirectory(sub, old); AgeDirectory(tree, old);
        assert("v35_added_semantic_marker_blocks_execution", initial &&
            !whole.ExecutionPlan!.TryValidateTarget(archive!, out why) &&
            !whole.ExecutionPlan.TryValidateRecycleFile(archive!, archivedFile!, out why));
        assert("v35_nested_git_file_blocks_freeze", !CleanupExecutionPlan.TryFreeze(whole, settings, now, default, out why) &&
            whole.ScanSkippedReasons.GetValueOrDefault("SkippedGitRepo") == 1);
        assert("v35_sensitive_asset_families", new[] { ".hg", ".svn", ".env", ".env.local", "credentials.json",
            "id_ed25519", "client.pem", "bundle.pfx", "db.sqlite-wal", "vault.kdbx", "ComfyUI", "Login Data-journal",
            "Local Storage", "repo.csproj" }.All(x => SemanticContentGuard.Protects(x, true)));
        string empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
        AgeDirectory(empty, old);
        whole.Path = empty;
        assert("v35_empty_directory_never_scheduled", !CleanupExecutionPlan.TryFreeze(whole, settings, now, default, out why));
        item.FileCount = 5001;
        assert("v35_oversized_preview_is_readonly", !CleanupExecutionPlan.TryFreeze(item, settings, now, default, out why) &&
            item.ExecutionPlan == null);
    }
}
