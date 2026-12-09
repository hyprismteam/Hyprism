// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Hyprism.Core.Models;
using Hyprism.Core.Infrastructure;
using Hyprism.Core.Integrations.Hytale;
using Hyprism.Core.Accounts;

namespace Hyprism.Core.Game.Sources;

/// <summary>
/// Exception thrown when Hytale API returns 401/403, indicating token needs refresh
/// </summary>
internal class HytaleAuthExpiredException : Exception
{
    public HytaleAuthExpiredException(string message) : base(message) { }
}

/// <summary>
/// Version source for official Hytale servers.
/// Requires an authenticated Hytale account with a purchased game
/// </summary>
/// <remarks>
/// Endpoint: https://account-data.hytale.com/patches/{os}/{arch}/{channel}/{from_build}
/// The official API returns patch steps with signed download URLs.
/// Automatically refreshes access token on auth errors
/// </remarks>
public class HytaleVersionSource : IVersionSource
{
    private const string PatchesApiBaseUrl = "https://account-data.hytale.com/patches";
    private const string VersionManifestApiBaseUrl = "https://account-data.hytale.com/game-assets/version";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);
    private const int MaxAuthRetries = 2;

    private readonly string _appDir;
    private readonly HttpClient _httpClient;
    private readonly HytaleAuthenticator _authService;
    private readonly IConfigStore _configStore;
    private readonly IProfileManager _profiles;
    private readonly SemaphoreSlim _fetchLock = new(1, 1);

    private readonly Dictionary<string, (DateTime CachedAt, OfficialPatchesResponse Response)> _cache = [];
    private readonly Dictionary<string, (DateTime CachedAt, string? VersionName)> _versionNameCache = [];

    /// <summary>
    /// Creates an official Hytale version source
    /// </summary>
    /// <param name="appDir">The application data directory</param>
    /// <param name="httpClient">The HTTP client used for Hytale API requests</param>
    /// <param name="authService">The official account authentication service</param>
    /// <param name="configStore">The launcher configuration service</param>
    /// <param name="profiles">The active profile service</param>
    public HytaleVersionSource(string appDir, HttpClient httpClient, HytaleAuthenticator authService, IConfigStore configStore, IProfileManager profiles)
    {
        _appDir = appDir;
        _httpClient = httpClient;
        _authService = authService;
        _configStore = configStore;
        _profiles = profiles;
    }

    #region IVersionSource Implementation

    /// <inheritdoc/>
    public string SourceId => "hytale";

    /// <inheritdoc/>
    public VersionSourceType Type => VersionSourceType.Official;

    /// <inheritdoc/>
    public bool IsAvailable => HasAnyOfficialProfile();

    /// <summary>
    /// Checks if there's any official profile with a session file
    /// </summary>
    private bool HasAnyOfficialProfile()
    {
        if (!string.IsNullOrWhiteSpace(_authService.CurrentSession?.RefreshToken))
            return true;

        var profiles = _profiles.GetProfiles();
        if (!profiles.Any(p => p.IsOfficial))
            return false;

        foreach (var profile in profiles.Where(p => p.IsOfficial))
        {
            var profileDir = LauncherUtilities.GetProfileFolderPath(_appDir, profile, createIfMissing: false, migrateLegacyByName: true);
            var sessionPath = TokenStore.GetSessionFilePath(profileDir, _appDir);
            if (!string.IsNullOrWhiteSpace(TokenStore.Load(sessionPath)?.RefreshToken))
                return true;
        }

        return false;
    }

    /// <inheritdoc/>
    public int Priority => 0;

    /// <inheritdoc/>
    public VersionSourceLayoutInfo LayoutInfo => new()
    {
        FullBuildLocation = "Official API: /patches/{os}/{arch}/{branch}/0 (latest full build)",
        PatchLocation = "Official API: /patches/{os}/{arch}/{branch}/{fromBuild} (signed incremental steps)",
        CachePolicy = "In-memory TTL 15m by key os:arch:branch:fromBuild; patches cached by GameVersionCatalog in Cache/Game/Patches.json"
    };

    /// <inheritdoc/>
    public bool IsDiffBasedBranch(string branch) => false;

    /// <inheritdoc/>
    public async Task<List<CachedVersionEntry>> GetVersionsAsync(
        string os, string arch, string branch, CancellationToken ct = default)
    {
        var response = await GetPatchesAsync(os, arch, branch, 0, ct);
        if (response == null || response.Steps.Count == 0)
        {
            return [];
        }

        var latestStep = response.Steps.OrderByDescending(s => s.To).FirstOrDefault();
        if (latestStep == null)
        {
            return [];
        }

        var versionName = latestStep.VersionName ?? response.VersionName;
        if (string.IsNullOrWhiteSpace(versionName))
        {
            versionName = await GetVersionNameFromManifestAsync(branch, ct);
        }

        var entries = new List<CachedVersionEntry>
        {
            new() {
                Version = latestStep.To,
                VersionName = versionName,
                FromVersion = 0,
                PwrUrl = latestStep.Pwr,
                PwrHeadUrl = latestStep.PwrHead,
                SigUrl = latestStep.Sig
            }
        };

        return entries;
    }

    /// <inheritdoc/>
    public async Task<List<CachedPatchStep>> GetPatchChainAsync(
        string os, string arch, string branch, CancellationToken ct = default)
    {
        try
        {
            var patches = await GetPatchesAsync(os, arch, branch, 1, ct);
            if (patches == null || patches.Steps.Count == 0)
                return [];

            var latestBuild = patches.Steps.Max(step => step.To);
            var manifestVersionName = patches.Steps.Any(step => string.IsNullOrWhiteSpace(step.VersionName))
                ? patches.VersionName ?? await GetVersionNameFromManifestAsync(branch, ct)
                : null;

            return [.. patches.Steps.Select(s => new CachedPatchStep
            {
                From = s.From,
                To = s.To,
                VersionName = s.VersionName ?? (s.To == latestBuild ? manifestVersionName : null),
                PwrUrl = s.Pwr,
                PwrHeadUrl = s.PwrHead,
                SigUrl = s.Sig
            })];
        }
        catch (Exception ex)
        {
            Logger.Debug("HytaleSource", $"GetPatchChainAsync failed: {ex.Message}");
            return [];
        }
    }

    /// <inheritdoc/>
    public async Task<string?> GetDownloadUrlAsync(
        string os, string arch, string branch, int version, CancellationToken ct = default)
    {
        var versions = await GetVersionsAsync(os, arch, branch, ct);
        var entry = versions.FirstOrDefault(v => v.Version == version);
        return entry?.PwrUrl;
    }

    /// <inheritdoc/>
    public async Task<string?> GetDiffUrlAsync(
        string os, string arch, string branch, int fromVersion, int toVersion, CancellationToken ct = default)
    {
        var patches = await GetPatchesAsync(os, arch, branch, fromVersion, ct);
        if (patches == null) return null;

        var step = patches.Steps.FirstOrDefault(s => s.From == fromVersion && s.To == toVersion);
        return step?.Pwr;
    }

    /// <inheritdoc/>
    public Task PreloadAsync(CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    #endregion

    #region Internal API Methods

    /// <summary>
    /// Fetches patches from the official Hytale API.
    /// Automatically retries with token refresh on auth errors
    /// </summary>
    internal async Task<OfficialPatchesResponse?> GetPatchesAsync(
        string os, string arch, string branch, int fromBuild = 0, CancellationToken ct = default)
    {
        return await FetchWithTokenRefreshAsync(
            async (accessToken) => await FetchPatchesInternalAsync(os, arch, branch, fromBuild, accessToken, ct),
            ct);
    }

    /// <summary>
    /// Internal method that performs the actual patches fetch
    /// </summary>
    private async Task<OfficialPatchesResponse?> FetchPatchesInternalAsync(
        string os, string arch, string branch, int fromBuild, string accessToken, CancellationToken ct)
    {
        string cacheKey = $"{os}:{arch}:{branch}:{fromBuild}";

        if (_cache.TryGetValue(cacheKey, out var cached) && DateTime.UtcNow - cached.CachedAt < CacheTtl)
        {
            Logger.Debug("HytaleSource", $"Using cached patches for {cacheKey}");
            return cached.Response;
        }

        await _fetchLock.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(cacheKey, out cached) && DateTime.UtcNow - cached.CachedAt < CacheTtl)
            {
                return cached.Response;
            }

            string url = $"{PatchesApiBaseUrl}/{os}/{arch}/{branch}/{fromBuild}";
            Logger.Info("HytaleSource", $"Fetching patches from {url}...");

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            await HytaleLauncherHeaders.ApplyOfficialHeadersAsync(request, _httpClient, branch, ct);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));

            using var response = await _httpClient.SendAsync(request, cts.Token);

            if (response.StatusCode == HttpStatusCode.Unauthorized ||
                response.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new HytaleAuthExpiredException($"Auth error: {response.StatusCode}");
            }

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(cts.Token);
                Logger.Warning("HytaleSource", $"Patches API returned {response.StatusCode}: {errorBody}");
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cts.Token);
            var patchesResponse = JsonSerializer.Deserialize<OfficialPatchesResponse>(json);

            if (patchesResponse != null)
            {
                _cache[cacheKey] = (DateTime.UtcNow, patchesResponse);
                Logger.Success("HytaleSource", $"Got {patchesResponse.Steps.Count} patch steps for {branch}");
            }

            return patchesResponse;
        }
        catch (HytaleAuthExpiredException)
        {
            throw;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Logger.Warning("HytaleSource", "Patches API request timed out");
            return null;
        }
        catch (Exception ex)
        {
            Logger.Warning("HytaleSource", $"Failed to fetch patches: {ex.Message}");
            return null;
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    /// <summary>
    /// Gets the human-readable version from the official game-assets manifest.
    /// The authenticated endpoint may return a signed URL to a second JSON manifest
    /// instead of returning the version object directly
    /// </summary>
    private async Task<string?> GetVersionNameFromManifestAsync(string branch, CancellationToken ct)
    {
        var cacheKey = branch.Trim().ToLowerInvariant();
        lock (_versionNameCache)
        {
            if (_versionNameCache.TryGetValue(cacheKey, out var cached) &&
                DateTime.UtcNow - cached.CachedAt < CacheTtl)
            {
                return cached.VersionName;
            }
        }

        var versionName = await FetchWithTokenRefreshAsync(
            async accessToken => await FetchVersionManifestNameAsync(branch, accessToken, ct),
            ct);

        lock (_versionNameCache)
        {
            _versionNameCache[cacheKey] = (DateTime.UtcNow, versionName);
        }

        return versionName;
    }

    private async Task<string?> FetchVersionManifestNameAsync(
        string branch, string accessToken, CancellationToken ct)
    {
        var url = $"{VersionManifestApiBaseUrl}/{Uri.EscapeDataString(branch)}.json";
        Logger.Info("HytaleSource", $"Fetching version manifest from {url}...");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        await HytaleLauncherHeaders.ApplyOfficialHeadersAsync(request, _httpClient, branch, cts.Token);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (response.StatusCode == HttpStatusCode.Unauthorized ||
            response.StatusCode == HttpStatusCode.Forbidden)
        {
            throw new HytaleAuthExpiredException($"Auth error while fetching version manifest: {response.StatusCode}");
        }

        if (!response.IsSuccessStatusCode)
        {
            Logger.Warning("HytaleSource", $"Version manifest returned {response.StatusCode}");
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cts.Token);
        var versionName = ParseVersionManifestName(json, out var signedManifestUrl);
        if (!string.IsNullOrWhiteSpace(versionName) || string.IsNullOrWhiteSpace(signedManifestUrl))
        {
            return versionName;
        }

        using var signedResponse = await _httpClient.GetAsync(
            signedManifestUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cts.Token);
        if (!signedResponse.IsSuccessStatusCode)
        {
            Logger.Warning("HytaleSource", $"Signed version manifest returned {signedResponse.StatusCode}");
            return null;
        }

        var signedJson = await signedResponse.Content.ReadAsStringAsync(cts.Token);
        return ParseVersionManifestName(signedJson, out _);
    }

    private static string? ParseVersionManifestName(string json, out string? signedManifestUrl)
    {
        signedManifestUrl = null;

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            var versionName = FindJsonString(root,
                "version", "versionName", "gameVersion", "game_version", "displayVersion", "display_version");
            if (!string.IsNullOrWhiteSpace(versionName))
            {
                return versionName;
            }

            signedManifestUrl = FindJsonString(root, "url");
            return null;
        }
        catch (JsonException)
        {
            Logger.Warning("HytaleSource", "Official version manifest was not valid JSON");
            return null;
        }
    }

    private static string? FindJsonString(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        foreach (var property in element.EnumerateObject())
        {
            if (names.Any(name => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) &&
                property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
        }

        return null;
    }

    /// <summary>
    /// Executes an API call with automatic token refresh on auth errors.
    /// Uses GetValidOfficialSessionAsync to get session from ANY official profile
    /// </summary>
    /// <typeparam name="T">The return type of the API call.</typeparam>
    /// <param name="apiCall">Function that takes access token and returns result</param>
    /// <param name="ct">Cancellation token</param>
    /// <returns>Result of the API call, or default if all retries fail</returns>
    private async Task<T?> FetchWithTokenRefreshAsync<T>(
        Func<string, Task<T?>> apiCall,
        CancellationToken ct = default) where T : class
    {
        string? rejectedAccessToken = null;
        for (int attempt = 0; attempt < MaxAuthRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            var session = rejectedAccessToken is null
                ? await _authService.GetValidOfficialSessionAsync(ct)
                : await _authService.RefreshOfficialSessionAsync(rejectedAccessToken, ct);
            if (session == null)
            {
                Logger.Debug("HytaleSource", "No valid Hytale session available from any official profile");
                return default;
            }

            var accessToken = session.AccessToken;
            try
            {
                return await apiCall(accessToken);
            }
            catch (HytaleAuthExpiredException ex)
            {
                if (attempt < MaxAuthRetries - 1)
                {
                    Logger.Warning("HytaleSource", $"Auth error ({ex.Message}), forcing token refresh (attempt {attempt + 1}/{MaxAuthRetries})...");

                    rejectedAccessToken = accessToken;
                    ClearCache();
                }
                else
                {
                    Logger.Error("HytaleSource", $"Auth failed after {MaxAuthRetries} attempts, giving up");
                    return default;
                }
            }
        }

        return default;
    }

    /// <summary>
    /// Gets the access token from the current Hytale session
    /// </summary>
    /// <returns>The access token, or null when unavailable</returns>
    public string? GetAccessToken() => _authService.CurrentSession?.AccessToken;

    /// <summary>
    /// Clears the patches cache. Call after re-authentication
    /// </summary>
    public void ClearCache()
    {
        _cache.Clear();
        lock (_versionNameCache)
        {
            _versionNameCache.Clear();
        }
        Logger.Info("HytaleSource", "Cache cleared");
    }

    #endregion

    #region Speed Testing

    private static readonly TimeSpan SpeedTestCacheTtl = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AvailabilityCacheTtl = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _speedTestLock = new(1, 1);
    private MirrorSpeedTestResult? _speedTestResult;
    private MirrorSpeedTestResult? _availabilityResult;
    private bool _availabilityHadOfficialAccount;

    /// <summary>
    /// Returns cached speed test result if still valid
    /// </summary>
    /// <returns>The cached speed test result, or null when unavailable</returns>
    public MirrorSpeedTestResult? GetCachedSpeedTest()
    {
        if (_speedTestResult == null)
            return null;

        if (DateTime.UtcNow - _speedTestResult.TestedAt > SpeedTestCacheTtl)
            return null;

        return _speedTestResult;
    }

    /// <summary>
    /// Tests official CDN speed (ping and download speed).
    /// Uses authenticated requests to download real game data
    /// </summary>
    /// <returns>A task that completes with the official source speed test result</returns>
    public async Task<MirrorSpeedTestResult> TestSpeedAsync(CancellationToken ct = default)
    {
        var cached = GetCachedSpeedTest();
        if (cached != null)
        {
            Logger.Debug("HytaleSource", $"Using cached speed test: {cached.PingMs}ms, {cached.SpeedMBps:F2} MB/s");
            return cached;
        }

        await _speedTestLock.WaitAsync(ct);
        try
        {
            cached = GetCachedSpeedTest();
            if (cached != null)
                return cached;

            var result = new MirrorSpeedTestResult
            {
                MirrorId = SourceId,
                MirrorUrl = "https://cdn.hytale.com",
                MirrorName = "Hytale",
                TestedAt = DateTime.UtcNow
            };

            try
            {
                var pingStart = DateTime.UtcNow;
                using var pingCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                pingCts.CancelAfter(TimeSpan.FromSeconds(5));

                using var pingRequest = new HttpRequestMessage(
                    HttpMethod.Head,
                    "https://account-data.hytale.com/");
                using var pingResponse = await _httpClient.SendAsync(pingRequest, pingCts.Token);

                result.PingMs = (long)(DateTime.UtcNow - pingStart).TotalMilliseconds;

                var os = LauncherUtilities.GetOS();
                var arch = LauncherUtilities.GetArch();

                var patchesResponse = await GetPatchesAsync(os, arch, "pre-release", 0, ct);

                if (patchesResponse?.Steps == null || patchesResponse.Steps.Count == 0)
                {
                    Logger.Warning("HytaleSource", "No patches available for speed test");
                    result.IsAvailable = pingResponse.IsSuccessStatusCode;
                    _speedTestResult = result;
                    return result;
                }

                var testPatch = patchesResponse.Steps.FirstOrDefault();
                if (string.IsNullOrEmpty(testPatch?.Pwr))
                {
                    Logger.Warning("HytaleSource", "No valid patch URL for speed test");
                    result.IsAvailable = pingResponse.IsSuccessStatusCode;
                    _speedTestResult = result;
                    return result;
                }

                result.IsAvailable = true;

                const int testSizeBytes = 10 * 1024 * 1024;
                var speedStart = DateTime.UtcNow;
                using var speedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                speedCts.CancelAfter(TimeSpan.FromSeconds(30));

                using var request = new HttpRequestMessage(HttpMethod.Get, testPatch.Pwr);
                request.Headers.Range = new RangeHeaderValue(0, testSizeBytes - 1);

                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, speedCts.Token);

                if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.PartialContent)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(speedCts.Token);
                    var buffer = new byte[81920];
                    long totalRead = 0;
                    int bytesRead;

                    while ((bytesRead = await stream.ReadAsync(buffer, speedCts.Token)) > 0)
                    {
                        totalRead += bytesRead;
                        if (totalRead >= testSizeBytes) break;
                    }

                    var elapsed = (DateTime.UtcNow - speedStart).TotalSeconds;

                    if (elapsed > 0 && totalRead > 0)
                    {
                        result.SpeedMBps = (totalRead / 1_048_576.0) / elapsed;
                    }

                    Logger.Debug("HytaleSource", $"Downloaded {totalRead / 1024.0:F1} KB in {elapsed:F2}s");
                }
                else
                {
                    Logger.Warning("HytaleSource", $"Speed test download failed: {response.StatusCode}");
                }

                Logger.Success("HytaleSource", $"Speed test: {result.PingMs}ms ping, {result.SpeedMBps:F2} MB/s");
            }
            catch (OperationCanceledException)
            {
                Logger.Warning("HytaleSource", "Speed test timed out");
                result.IsAvailable = false;
            }
            catch (Exception ex)
            {
                Logger.Warning("HytaleSource", $"Speed test error: {ex.Message}");
                result.IsAvailable = false;
            }

            _speedTestResult = result;
            return result;
        }
        finally
        {
            _speedTestLock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<MirrorSpeedTestResult> ProbeAvailabilityAsync(CancellationToken ct = default)
    {
        var hasOfficialAccount = IsAvailable;
        if (_availabilityResult is not null &&
            _availabilityHadOfficialAccount == hasOfficialAccount &&
            DateTime.UtcNow - _availabilityResult.TestedAt <= AvailabilityCacheTtl)
        {
            return _availabilityResult;
        }

        var result = new MirrorSpeedTestResult
        {
            MirrorId = SourceId,
            MirrorUrl = "https://account-data.hytale.com",
            MirrorName = "Hytale",
            PingMs = -1,
            TestedAt = DateTime.UtcNow
        };

        _availabilityHadOfficialAccount = hasOfficialAccount;
        if (!hasOfficialAccount)
        {
            _availabilityResult = result;
            return result;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var startedAt = DateTime.UtcNow;
            var os = LauncherUtilities.GetOS();
            var arch = LauncherUtilities.GetArch();
            foreach (var branch in new[] { "release", "pre-release" })
            {
                var patches = await GetPatchesAsync(os, arch, branch, 0, timeout.Token);
                if (patches?.Steps is { Count: > 0 })
                {
                    result.IsAvailable = true;
                    break;
                }
            }

            result.PingMs = result.IsAvailable
                ? Math.Max(0, (long)(DateTime.UtcNow - startedAt).TotalMilliseconds)
                : -1;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result.IsAvailable = false;
        }
        catch (Exception ex)
        {
            Logger.Debug("HytaleSource", $"Availability probe failed: {ex.Message}");
            result.IsAvailable = false;
        }

        _availabilityResult = result;
        return result;
    }

    #endregion
}
