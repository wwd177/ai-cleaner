using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AICleaner;

internal static class SettingsValidationChecks
{
    internal static void Run(string sandbox, Action<string, bool> assert)
    {
        string path = Path.Combine(sandbox, "settings-schema-check.json");
        using var isolation = SettingsStore.EnterIsolatedTestScope(path);
        _ = SettingsStore.GetCleanupPolicyRevision();
        assert("settings_first_install_defaults", !SettingsStore.IsSettingsCorrupted && !File.Exists(path));

        string protectedFolder = Path.Combine(sandbox, "retained");
        // v2.3 persisted all eight of these fields and did not export a FormatTag.
        string legacy = JsonSerializer.Serialize(new
        {
            TempMinAgeDays = 3, WorkspaceMinSizeMB = 200, WorkspaceMinAgeDays = 7,
            CustomCodexCacheRoot = "", ExtraWorkspaceRoots = Array.Empty<string>(),
            ExtraProtectedSubtrees = new[] { protectedFolder }, ExtraBackupDirs = Array.Empty<string>(),
            WhitelistedPaths = new[] { protectedFolder }
        });
        File.WriteAllText(path, legacy);
        var oldSettings = SettingsStore.ReloadFromDisk();
        assert("settings_legacy_protection_retained", !SettingsStore.IsSettingsCorrupted &&
            oldSettings.WhitelistedPaths.SequenceEqual(new[] { protectedFolder }) &&
            SettingsStore.TryImportFromFile(path, out _, commit: false));

        File.WriteAllText(path, legacy.Replace("WhitelistedPaths", "whitelistedPaths", StringComparison.Ordinal));
        assert("settings_case_consistent", SettingsStore.ReloadFromDisk().WhitelistedPaths.Contains(protectedFolder));

        bool Rejects(string json)
        {
            File.WriteAllText(path, json);
            try { _ = SettingsStore.GetCleanupPolicyRevision(); return false; }
            catch (InvalidDataException) { }
            return SettingsStore.IsSettingsCorrupted && !SettingsStore.TryImportFromFile(path, out _, commit: false);
        }
        var schema = JsonNode.Parse(legacy)!.AsObject();
        schema["WhitelistedPaths"] = null;
        assert("settings_null_protection_rejected", Rejects(schema.ToJsonString()));
        schema.Remove("WhitelistedPaths");
        assert("settings_missing_protection_rejected", Rejects(schema.ToJsonString()));
        assert("settings_malformed_or_unrelated_rejected", Rejects("{") && Rejects("{}") && Rejects("{\"unrelated\":true}"));
        assert("settings_tag_only_rejected", Rejects("{\"FormatTag\":\"ai-cleaner-settings-v1\"}"));
        assert("settings_unknown_version_rejected", Rejects(legacy.Insert(1, "\"FormatTag\":\"other\",")));
        assert("settings_duplicate_protection_rejected", Rejects(legacy.Insert(1, "\"whitelistedPaths\":[],")));

        using var mutex = new Mutex(true);
        try
        {
            bool ranWithoutLock = false;
            bool timedOut = Task.Run(() =>
            {
                try { SettingsStore.WithMutex(mutex, TimeSpan.Zero, () => ranWithoutLock = true); return false; }
                catch (TimeoutException) { return true; }
            }).GetAwaiter().GetResult();
            assert("settings_mutex_timeout_blocks_write", timedOut && !ranWithoutLock);
        }
        finally { mutex.ReleaseMutex(); }
    }
}
