using System.Net.Http;
using System.Text.RegularExpressions;

namespace AICleaner;

public sealed record UpdateCheckResult(
    bool Succeeded,
    bool HasUpdate,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseUrl,
    string Message);

/// <summary>
/// Strictly user-initiated (zero background telemetry) GitHub Release checker.
/// Resolves official https://github.com/wwd177/ai-cleaner/releases/latest redirect (immune to anonymous API rate limits),
/// validates semantic tag format strictly, and constructs release URLs exclusively from the pinned repository constant.
/// </summary>
public static partial class UpdateCheckService
{
    public const string RepoReleasesBaseUrl = "https://github.com/wwd177/ai-cleaner/releases";
    private const string LatestReleaseUrl = RepoReleasesBaseUrl + "/latest";

    [GeneratedRegex(@"^v?(\d+\.\d+\.\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerTagRegex();

    [GeneratedRegex(@"/releases/tag/(v\d+\.\d+\.\d+)(?:[/?#]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RedirectTagRegex();

    public static bool TryCompareVersions(string currentRaw, string latestRaw, out bool hasUpdate, out string normalizedLatest)
    {
        hasUpdate = false;
        normalizedLatest = "";
        var mCur = SemVerTagRegex().Match((currentRaw ?? "").Trim());
        var mLat = SemVerTagRegex().Match((latestRaw ?? "").Trim());
        if (!mCur.Success || !mLat.Success) return false;
        if (!Version.TryParse(mCur.Groups[1].Value, out var vCur)) return false;
        if (!Version.TryParse(mLat.Groups[1].Value, out var vLat)) return false;

        normalizedLatest = "v" + mLat.Groups[1].Value;
        hasUpdate = vLat > vCur;
        return true;
    }

    public static string BuildPinnedReleaseTagUrl(string validatedTag)
    {
        var m = SemVerTagRegex().Match((validatedTag ?? "").Trim());
        return m.Success
            ? $"{RepoReleasesBaseUrl}/tag/v{m.Groups[1].Value}"
            : RepoReleasesBaseUrl;
    }

    public static async Task<UpdateCheckResult> CheckLatestAsync(CancellationToken externalCt = default)
    {
        bool en = Loc.IsEnglish;
        string current = "v" + CliRunner.AppVersion;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        cts.CancelAfter(TimeSpan.FromSeconds(6));

        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"AICleaner/{CliRunner.AppVersion}");

            using var req = new HttpRequestMessage(HttpMethod.Head, LatestReleaseUrl);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);

            string? location = resp.Headers.Location?.ToString();
            if (string.IsNullOrWhiteSpace(location))
            {
                // Fallback to GET if proxy rewrites HEAD
                using var getResp = await http.GetAsync(LatestReleaseUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                location = getResp.Headers.Location?.ToString() ?? getResp.RequestMessage?.RequestUri?.ToString();
            }

            if (string.IsNullOrWhiteSpace(location))
            {
                return new UpdateCheckResult(false, false, current, "", RepoReleasesBaseUrl,
                    en ? "Unable to resolve latest release tag from GitHub." : "未能从 GitHub 解析到最新版本标签。");
            }

            var match = RedirectTagRegex().Match(location);
            if (!match.Success || !TryCompareVersions(current, match.Groups[1].Value, out bool hasUpdate, out string normLatest))
            {
                return new UpdateCheckResult(false, false, current, "", RepoReleasesBaseUrl,
                    en ? "Received an unrecognized version format from GitHub Releases." : "GitHub Releases 返回了无法识别的版本号格式。");
            }

            string safeUrl = BuildPinnedReleaseTagUrl(normLatest);
            string msg = hasUpdate
                ? (en
                    ? $"New version {normLatest} is available (current: {current}). Open official GitHub Release page?"
                    : $"发现新版本 {normLatest}（当前版本：{current}），是否打开 GitHub 官方发布页下载？")
                : (en
                    ? $"You are already on the latest version ({current})."
                    : $"当前已是最新版本（{current}），无需更新。");

            return new UpdateCheckResult(true, hasUpdate, current, normLatest, safeUrl, msg);
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, false, current, "", RepoReleasesBaseUrl,
                en ? "Update check timed out (6s). Check network or open GitHub Releases manually."
                   : "检查更新超时（6 秒），请检查网络连接或稍后重试。");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, false, current, "", RepoReleasesBaseUrl,
                en ? $"Update check failed: {ex.Message}" : $"检查更新失败：{ex.Message}");
        }
    }
}
