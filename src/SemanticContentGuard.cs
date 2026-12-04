using System.IO;

namespace AICleaner;

internal static class SemanticContentGuard
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".ssh", ".gnupg", ".aws", ".kube", ".npmrc", ".netrc",
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "credentials.json", "credentials",
        "ComfyUI", "custom_nodes", "extra_model_paths.yaml", "Login Data", "Login Data For Account",
        "Cookies", "Local State", "Web Data", "Local Storage", "Session Storage", "IndexedDB"
    };
    private static readonly HashSet<string> ProtectedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".pfx", ".p12", ".ppk", ".sqlite", ".sqlite3", ".db", ".kdbx"
    };
    private static readonly HashSet<string> ProjectMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "package.json", "Cargo.toml", "pyproject.toml", "CMakeLists.txt", "go.mod", "pom.xml",
        "settings.gradle", "settings.gradle.kts"
    };
    private static readonly string[] DatabaseSidecarSuffixes = { "-wal", "-shm", "-journal" };

    internal static bool Protects(string name, bool includeProjectMarkers)
    {
        if (ProtectedNames.Contains(name) || name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (string suffix in DatabaseSidecarSuffixes)
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return Protects(name[..^suffix.Length], includeProjectMarkers);
        string extension = Path.GetExtension(name);
        return ProtectedExtensions.Contains(extension) || (includeProjectMarkers &&
            (ProjectMarkers.Contains(name) || extension.Equals(".sln", StringComparison.OrdinalIgnoreCase) ||
             extension.Equals(".slnx", StringComparison.OrdinalIgnoreCase) || extension.EndsWith("proj", StringComparison.OrdinalIgnoreCase)));
    }

    internal static bool IsPlaceholderOrLink(FileAttributes attributes) =>
        (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000)) != 0;
}
