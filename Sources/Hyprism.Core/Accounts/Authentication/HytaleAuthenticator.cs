// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hyprism.Core.Models;
using Hyprism.Core.Infrastructure;
using Hyprism.Core.Integrations.Hytale;

namespace Hyprism.Core.Accounts;

/// <summary>
/// Handles Hytale OAuth 2.0 Authorization Code flow with PKCE.
/// Used to authenticate official Hytale accounts and obtain session tokens
/// for launching the game in authenticated mode
/// </summary>
/// <remarks>
/// Session data is stored per-profile in the profile's folder to support
/// multiple Hytale accounts across different launcher profiles
/// </remarks>
public class HytaleAuthenticator : IHytaleAuthenticator
{
    private const string AuthUrl = "https://oauth.accounts.hytale.com/oauth2/auth";
    private const string TokenUrl = "https://oauth.accounts.hytale.com/oauth2/token";
    private const string LauncherDataUrl = "https://account-data.hytale.com/my-account/get-launcher-data";
    private const string SessionUrl = "https://sessions.hytale.com/game-session/new";
    private const string ClientId = "hytale-launcher";
    private const string RedirectUri = "https://accounts.hytale.com/consent/client";
    private const string Scopes = "openid offline auth:launcher";
    private const string CallbackPath = "/authorization-callback";

    private readonly HttpClient _httpClient;
    private readonly string _appDir;
    private readonly IConfigStore _configStore;
    private readonly IOAuthCallbackPageRenderer _callbackPageRenderer;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    private string? _pendingCodeVerifier;
    private string? _pendingState;
    private TaskCompletionSource<string>? _authCodeTcs;
    private HttpListener? _callbackListener;

    /// <summary>
    /// The current auth session, or null if not logged in
    /// </summary>
    public HytaleAuthSession? CurrentSession => _currentSession;

    private HytaleAuthSession? _currentSession;

    /// <inheritdoc/>
    public event Action? SessionStateChanged;

    /// <inheritdoc/>
    public bool RequiresSignIn(Profile? profile = null)
    {
        if (profile is not null)
            return profile.IsOfficial && !HasSavedRefreshToken(profile);

        if (!string.IsNullOrWhiteSpace(CurrentSession?.RefreshToken))
            return false;

        var officialProfiles = ReadProfilesCache().Where(candidate => candidate.IsOfficial).ToList();
        return officialProfiles.Count > 0 && !officialProfiles.Any(HasSavedRefreshToken);
    }

    private bool HasSavedRefreshToken(Profile profile) =>
        !string.IsNullOrWhiteSpace(TokenStore.Load(GetProfileSessionPath(profile))?.RefreshToken);

    /// <summary>
    /// Creates the official Hytale authentication service and restores the current profile session
    /// </summary>
    /// <param name="httpClient">The HTTP client used for OAuth requests</param>
    /// <param name="appDir">The application data directory</param>
    /// <param name="configStore">The launcher configuration service</param>
    /// <param name="callbackPageRenderer">Optional host renderer for the browser callback page</param>
    public HytaleAuthenticator(
        HttpClient httpClient,
        string appDir,
        IConfigStore configStore,
        IOAuthCallbackPageRenderer? callbackPageRenderer = null)
    {
        _httpClient = httpClient;
        _appDir = appDir;
        _configStore = configStore;
        _callbackPageRenderer = callbackPageRenderer ?? DefaultOAuthCallbackPageRenderer.Instance;

        LoadSession();
    }

    /// <summary>
    /// Starts the OAuth login flow, asks the host to present the authorization URI, waits for the callback and exchanges the code for tokens
    /// </summary>
    /// <param name="authorizationUriPresenter">Host callback that presents the authorization URI</param>
    /// <param name="cancellationToken">Token used to cancel authorization</param>
    /// <returns>The authenticated session, or null on failure/cancellation</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="authorizationUriPresenter"/> is <see langword="null"/></exception>
    [SuppressMessage(
        "Reliability",
        "CA2025:Ensure tasks using an IDisposable instance complete before the instance is disposed",
        Justification = "Both cleanup paths stop the listener and await the callback task before the listener leaves scope")]
    public async Task<HytaleAuthSession?> LoginAsync(
        AuthUriPresenter authorizationUriPresenter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(authorizationUriPresenter);

        StopListener();
        using var listener = new HttpListener();
        Task? callbackTask = null;

        try
        {
            var codeVerifier = GenerateCodeVerifier();
            var codeChallenge = GenerateCodeChallenge(codeVerifier);
            _pendingCodeVerifier = codeVerifier;

            var port = FindAvailablePort();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();
            _callbackListener = listener;

            _authCodeTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

            var callbackState = GenerateRandomString(26);
            var state = GenerateState(callbackState, port);
            _pendingState = callbackState;

            var authUrl = $"{AuthUrl}?access_type=offline" +
                          $"&client_id={Uri.EscapeDataString(ClientId)}" +
                          $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
                          $"&code_challenge_method=S256" +
                          $"&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                          $"&response_type=code" +
                          $"&scope={Uri.EscapeDataString(Scopes)}" +
                          $"&state={Uri.EscapeDataString(state)}";

            // Match the official launcher order: listen before opening the browser
            callbackTask = ListenForCallbackAsync(listener, cancellationToken);

            Logger.Info("HytaleAuth", "Requesting presentation of the Hytale authorization page");
            var authorizationUri = new Uri(authUrl, UriKind.Absolute);
            if (!await authorizationUriPresenter(authorizationUri, cancellationToken))
            {
                Logger.Warning("HytaleAuth", "The host could not present the Hytale authorization page");
                return null;
            }

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            linkedCts.Token.Register(() => _authCodeTcs.TrySetCanceled());

            string authCode;
            try
            {
                authCode = await _authCodeTcs.Task;
            }
            catch (OperationCanceledException)
            {
                Logger.Warning("HytaleAuth", "Login cancelled or timed out");
                return null;
            }
            finally
            {
                if (_authCodeTcs?.Task.IsCanceled == true)
                    listener.Close();
                await callbackTask;
                callbackTask = null;
                _callbackListener = null;
            }

            Logger.Info("HytaleAuth", "Exchanging auth code for tokens...");
            var tokenResponse = await ExchangeCodeForTokensAsync(authCode);
            if (tokenResponse == null)
            {
                Logger.Error("HytaleAuth", "Failed to exchange auth code for tokens");
                return null;
            }

            Logger.Info("HytaleAuth", "Fetching Hytale profiles...");
            List<HytaleProfile> allProfiles = await FetchProfileAsync(tokenResponse.AccessToken);
            HytaleProfile primaryProfile = allProfiles[0];

            Logger.Info("HytaleAuth", "Creating game session...");
            var gameSession = await CreateGameSessionAsync(tokenResponse.AccessToken, primaryProfile.Uuid);

            var session = new HytaleAuthSession
            {
                AccessToken = tokenResponse.AccessToken,
                RefreshToken = tokenResponse.RefreshToken,
                ExpiresAt = DateTime.UtcNow.AddSeconds(tokenResponse.ExpiresIn),
                Username = primaryProfile.Username,
                UUID = primaryProfile.Uuid,
                AccountOwnerId = primaryProfile.Owner,
                SessionToken = gameSession?.SessionToken ?? "",
                IdentityToken = gameSession?.IdentityToken ?? "",
                AccountProfiles = [.. allProfiles.Select(p => (p.Username, p.Uuid))]
            };

            _currentSession = session;

            Logger.Success("HytaleAuth", $"Logged in as {session.Username} ({session.UUID})");
            return session;
        }
        catch (Exception ex)
        {
            Logger.Error("HytaleAuth", $"Login failed: {ex.Message}");
            return null;
        }
        finally
        {
            if (listener.IsListening)
                listener.Close();
            if (callbackTask is not null)
                await callbackTask;
            if (ReferenceEquals(_callbackListener, listener))
                _callbackListener = null;
        }
    }

    /// <summary>
    /// Logs out: clears session from memory and disk
    /// </summary>
    public void Logout()
    {
        _currentSession = null;
        TokenStore.Delete(GetSessionFilePath());
        Logger.Info("HytaleAuth", "Logged out");
        SessionStateChanged?.Invoke();
    }

    /// <summary>
    /// Returns the current auth status (logged in, username, uuid)
    /// </summary>
    /// <returns>The current authentication status</returns>
    public object GetAuthStatus()
    {
        if (CurrentSession is { } session)
        {
            return new
            {
                loggedIn = true,
                username = session.Username,
                uuid = session.UUID,
                accountProfiles = session.AccountProfiles.Select(p => new { username = p.Username, uuid = p.Uuid }).ToList()
            };
        }
        return new { loggedIn = false, username = (string?)null, uuid = (string?)null };
    }

    /// <summary>
    /// Refreshes the access token if expired. Returns a valid session or null
    /// </summary>
    /// <returns>A task that completes with the current valid authentication session, or null when unavailable</returns>
    public Task<HytaleAuthSession?> GetValidSessionAsync() => GetSessionAsync(includeOtherProfiles: false);

    /// <summary>
    /// Forces a token refresh regardless of expiry time.
    /// Used when API returns 401/403 indicating token is invalid
    /// </summary>
    /// <returns>A task that completes with true when the operation succeeds; otherwise false</returns>
    public async Task<bool> ForceRefreshAsync() =>
        await GetSessionAsync(includeOtherProfiles: false, forceRefresh: true) is not null;

    /// <summary>
    /// Ensures a valid session with fresh game session tokens for launching.
    /// Always creates a new game session even if the access token is still valid,
    /// because game session tokens (identityToken/sessionToken) expire independently
    /// and must be refreshed before each launch
    /// </summary>
    /// <returns>A task that completes with a fresh authentication session for launch, or null when unavailable</returns>
    public async Task<HytaleAuthSession?> EnsureFreshSessionForLaunchAsync()
    {
        var session = await GetValidSessionAsync();
        if (session == null) return null;
        var sessionPath = GetSessionFilePath();

        Logger.Info("HytaleAuth", "Creating fresh game session for launch...");
        try
        {
            var gameSession = await CreateGameSessionAsync(session.AccessToken, session.UUID);
            if (gameSession != null)
            {
                session.SessionToken = gameSession.SessionToken;
                session.IdentityToken = gameSession.IdentityToken;
                if (ReferenceEquals(CurrentSession, session))
                    TokenStore.Save(sessionPath, session);
                Logger.Success("HytaleAuth", "Fresh game session tokens obtained");
            }
            else
            {
                Logger.Warning("HytaleAuth", "Failed to create fresh game session. Cached tokens will be used");
            }
        }
        catch (Exception ex)
        {
            Logger.Warning("HytaleAuth", $"Error creating fresh game session: {ex.Message}");
            // Cached game tokens may remain valid when renewal fails
        }

        return session;
    }

    #region OAuth Helpers

    private async Task ListenForCallbackAsync(HttpListener listener, CancellationToken ct)
    {
        try
        {
            while (listener.IsListening && !ct.IsCancellationRequested)
            {
                var context = await listener.GetContextAsync();
                var request = context.Request;
                var response = context.Response;

                if (!string.Equals(request.Url?.AbsolutePath, CallbackPath, StringComparison.Ordinal))
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    response.Close();
                    continue;
                }

                var query = request.QueryString;
                var code = query["code"];
                var error = query["error"];
                var returnedState = query["state"];

                string responseHtml;
                string? callbackCode = null;
                Exception? callbackException = null;
                if (string.IsNullOrEmpty(returnedState) ||
                    !string.Equals(returnedState, _pendingState, StringComparison.Ordinal))
                {
                    response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    responseHtml = _callbackPageRenderer.Render(
                        success: false,
                        "Invalid or missing OAuth state");
                    callbackException = new HytaleAuthException(
                        "invalid_oauth_state",
                        "Invalid or missing OAuth state");
                }
                else if (!string.IsNullOrEmpty(code))
                {
                    responseHtml = _callbackPageRenderer.Render(
                        success: true,
                        "Authorization completed successfully");
                    callbackCode = code;
                }
                else if (!string.IsNullOrEmpty(error))
                {
                    response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    responseHtml = _callbackPageRenderer.Render(success: false, $"OAuth error: {error}");
                    callbackException = new HytaleAuthException(error, $"OAuth error: {error}");
                }
                else
                {
                    response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    responseHtml = _callbackPageRenderer.Render(
                        success: false,
                        "Authorization callback did not contain a code or error");
                    callbackException = new HytaleAuthException(
                        "invalid_oauth_callback",
                        "Authorization callback did not contain a code or error");
                }

                var buffer = Encoding.UTF8.GetBytes(responseHtml);
                response.ContentType = "text/html; charset=utf-8";
                response.ContentLength64 = buffer.Length;
                response.KeepAlive = false;
                response.Close(buffer, willBlock: true);

                if (callbackCode is not null)
                    _authCodeTcs?.TrySetResult(callbackCode);
                else if (callbackException is not null)
                    _authCodeTcs?.TrySetException(callbackException);

                break;
            }
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            Logger.Warning("HytaleAuth", $"Callback listener error: {ex.Message}");
            _authCodeTcs?.TrySetException(ex);
        }
    }

    private void StopListener()
    {
        try
        {
            _callbackListener?.Close();
        }
        catch { }
        _callbackListener = null;
    }

    private async Task<TokenResponse?> ExchangeCodeForTokensAsync(string code)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["client_id"] = ClientId,
            ["code_verifier"] = _pendingCodeVerifier ?? ""
        });

        try
        {
            using var response = await _httpClient.PostAsync(TokenUrl, content);
            var json = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                Logger.Error("HytaleAuth", $"Token exchange failed ({response.StatusCode}): {json}");
                return null;
            }

            return JsonSerializer.Deserialize<TokenResponse>(json);
        }
        catch (Exception ex)
        {
            Logger.Error("HytaleAuth", $"Token exchange exception: {ex.Message}");
            return null;
        }
    }

    private async Task<List<HytaleProfile>> FetchProfileAsync(string accessToken)
    {
        try
        {
            var profileUrl = HytaleLauncherHeaders.BuildLauncherDataUrlWithClientId(LauncherDataUrl);
            using var request = new HttpRequestMessage(HttpMethod.Get, profileUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            await HytaleLauncherHeaders.ApplyOfficialHeadersAsync(request, _httpClient, "release");

            using var response = await _httpClient.SendAsync(request);
            var json = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                Logger.Error("HytaleAuth", $"Profile fetch failed ({response.StatusCode}): {json}");
                throw new HytaleAuthException("profile_fetch_failed", $"HTTP {response.StatusCode}");
            }

            var profilesResp = JsonSerializer.Deserialize<ProfilesResponse>(json);
            if (profilesResp?.Profiles == null || profilesResp.Profiles.Count == 0)
            {
                Logger.Warning("HytaleAuth", "No profiles found in Hytale account");
                throw new HytaleNoProfileException("No game profiles found in this Hytale account");
            }

            return [.. profilesResp.Profiles.Select(p => new HytaleProfile
            {
                Username = p.Username,
                Uuid = p.Uuid,
                Owner = profilesResp.Owner
            })];
        }
        catch (HytaleNoProfileException) { throw; }
        catch (HytaleAuthException) { throw; }
        catch (Exception ex)
        {
            Logger.Error("HytaleAuth", $"Profile fetch exception: {ex.Message}");
            throw new HytaleAuthException("profile_fetch_error", ex.Message);
        }
    }

    private async Task<GameSessionResponse?> CreateGameSessionAsync(string accessToken, string uuid)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, SessionUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            await HytaleLauncherHeaders.ApplyOfficialHeadersAsync(request, _httpClient, "release");
            request.Content = new StringContent(
                JsonSerializer.Serialize(new { uuid }),
                Encoding.UTF8,
                "application/json");

            using var response = await _httpClient.SendAsync(request);
            var json = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                Logger.Warning("HytaleAuth", $"Game session creation failed ({response.StatusCode}): {json}");
                return null;
            }

            return JsonSerializer.Deserialize<GameSessionResponse>(json);
        }
        catch (Exception ex)
        {
            Logger.Warning("HytaleAuth", $"Game session creation exception: {ex.Message}");
            return null;
        }
    }

    #endregion

    #region PKCE & State Helpers

    private static string GenerateCodeVerifier()
    {
        var bytes = new byte[32];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        return Base64UrlEncode(bytes);
    }

    private static string GenerateCodeChallenge(string verifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Base64UrlEncode(hash);
    }

    private static string GenerateState(string callbackState, int port)
    {
        var stateObj = new { state = callbackState, port = port.ToString() };
        var json = JsonSerializer.Serialize(stateObj);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    private static string GenerateRandomString(int length)
    {
        const string chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new byte[length];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(bytes);
        var result = new char[length];
        for (int i = 0; i < length; i++)
            result[i] = chars[bytes[i] % chars.Length];
        return new string(result);
    }

    private static string Base64UrlEncode(byte[] data)
    {
        return Convert.ToBase64String(data)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static int FindAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    #endregion

    #region Session Persistence

    /// <summary>
    /// Reads all profiles from the Profiles.json cache on disk
    /// </summary>
    private List<Profile> ReadProfilesCache()
    {
        try
        {
            var path = LauncherJsonFile.GetPath(
                LauncherUtilities.GetProfilesRoot(_appDir),
                "Profiles.json",
                "profiles.json");
            if (!File.Exists(path)) return [];
            return JsonSerializer.Deserialize<List<Profile>>(
                File.ReadAllText(path),
                JsonDefaults.CaseInsensitive) ?? [];
        }
        catch { return []; }
    }

    /// <summary>
    /// Gets the profile folder path for the current active profile.
    /// Returns null if no profile is active
    /// </summary>
    private string? GetCurrentProfileFolder()
    {
        var config = _configStore.Configuration;
        var selectedId = config.SelectedProfileId;
        if (string.IsNullOrEmpty(selectedId))
            return null;

        var profile = ReadProfilesCache().FirstOrDefault(p => p.Id == selectedId);
        if (profile == null)
            return null;

        return LauncherUtilities.GetProfileFolderPath(_appDir, profile);
    }

    /// <summary>
    /// Gets the session file path for the current profile.
    /// Falls back to app root if no profile is active (legacy behavior)
    /// </summary>
    private string GetSessionFilePath() => TokenStore.GetSessionFilePath(GetCurrentProfileFolder(), _appDir);

    /// <summary>
    /// Reloads session for the current profile. Call this after switching profiles
    /// </summary>
    public void ReloadSessionForCurrentProfile()
    {
        LoadSession();
        Logger.Info("HytaleAuth", CurrentSession != null
            ? $"Reloaded session for profile, user: {CurrentSession.Username}"
            : "No session for current profile");
    }

    /// <inheritdoc/>
    public Task<HytaleAuthSession?> GetValidOfficialSessionAsync(CancellationToken cancellationToken = default)
        => GetSessionAsync(includeOtherProfiles: true, cancellationToken);

    internal Task<HytaleAuthSession?> RefreshOfficialSessionAsync(
        string rejectedAccessToken, CancellationToken cancellationToken)
        => GetSessionAsync(includeOtherProfiles: true, cancellationToken, rejectedAccessToken: rejectedAccessToken);

    private string GetProfileSessionPath(Profile profile) => TokenStore.GetSessionFilePath(
        LauncherUtilities.GetProfileFolderPath(_appDir, profile, createIfMissing: false), _appDir);

    private async Task<HytaleAuthSession?> GetSessionAsync(
        bool includeOtherProfiles,
        CancellationToken cancellationToken = default,
        bool forceRefresh = false,
        string? rejectedAccessToken = null)
    {
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = CurrentSession;
            var currentPath = GetSessionFilePath();
            if (current is not null &&
                await GetUsableSessionAsync(current, currentPath, forceRefresh, rejectedAccessToken, cancellationToken)
                    .ConfigureAwait(false) is { } valid)
            {
                return valid;
            }

            if (!includeOtherProfiles)
                return null;

            foreach (var profile in ReadProfilesCache().Where(candidate => candidate.IsOfficial))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = GetProfileSessionPath(profile);
                if (current is not null && string.Equals(currentPath, path, StringComparison.Ordinal))
                    continue;

                if (TokenStore.Load(path) is { } saved &&
                    await GetUsableSessionAsync(saved, path, forceRefresh: false, rejectedAccessToken, cancellationToken)
                        .ConfigureAwait(false) is { } usable)
                {
                    return usable;
                }
            }

            return null;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task<HytaleAuthSession?> GetUsableSessionAsync(
        HytaleAuthSession session, string path, bool forceRefresh, string? rejectedAccessToken,
        CancellationToken cancellationToken)
    {
        if (!NeedsRefresh(session, forceRefresh, rejectedAccessToken))
            return session;

        using var refreshLock = await ExclusiveFileLock.AcquireAsync(
            Path.Combine(_appDir, "Runtime", "HytaleRefresh.lock"), TimeSpan.FromMinutes(2), cancellationToken)
            .ConfigureAwait(false);
        var saved = TokenStore.Load(path);
        if (saved is not null &&
            (saved.RefreshToken != session.RefreshToken || saved.AccessToken != session.AccessToken))
        {
            Interlocked.CompareExchange(ref _currentSession, saved, session);
            session = saved;
            if (!NeedsRefresh(session, forceRefresh, rejectedAccessToken))
                return session;
        }

        var (tokens, rejected) = await RequestRefreshAsync(session.RefreshToken, cancellationToken)
            .ConfigureAwait(false);

        // A browser sign-in may have saved new credentials while the refresh request was in flight.
        var latest = TokenStore.Load(path);
        if (latest?.RefreshToken != saved?.RefreshToken || latest?.AccessToken != saved?.AccessToken)
            return null;

        if (rejected)
        {
            TokenStore.Delete(path);
            Interlocked.CompareExchange(ref _currentSession, null, session);
            Logger.Warning("HytaleAuth", "Official Hytale credentials were rejected. Sign-in is required");
            SessionStateChanged?.Invoke();
            return null;
        }

        if (tokens is null)
            return null;

        session.AccessToken = tokens.AccessToken;
        if (!string.IsNullOrEmpty(tokens.RefreshToken))
            session.RefreshToken = tokens.RefreshToken;
        session.ExpiresAt = DateTime.UtcNow.AddSeconds(tokens.ExpiresIn);
        TokenStore.Save(path, session);
        Logger.Info("HytaleAuth", "Token refreshed successfully");
        return session;
    }

    private static bool NeedsRefresh(HytaleAuthSession session, bool forceRefresh, string? rejectedAccessToken) =>
        forceRefresh || session.ExpiresAt <= DateTime.UtcNow.AddMinutes(1) ||
        string.IsNullOrWhiteSpace(session.AccessToken) || string.IsNullOrWhiteSpace(session.RefreshToken) ||
        session.AccessToken == rejectedAccessToken;

    private async Task<(TokenResponse? Tokens, bool Rejected)> RequestRefreshAsync(
        string refreshToken, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
            return (null, true);

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = ClientId
        });

        try
        {
            using var response = await _httpClient.PostAsync(TokenUrl, content, cancellationToken).ConfigureAwait(false);
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                Logger.Warning("HytaleAuth", $"Token refresh failed ({response.StatusCode})");
                if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                {
                    using var error = JsonDocument.Parse(json);
                    return (null, error.RootElement.ValueKind == JsonValueKind.Object &&
                        error.RootElement.TryGetProperty("error", out var code) &&
                        code.ValueKind == JsonValueKind.String && code.ValueEquals("invalid_grant"));
                }
                return (null, false);
            }

            var tokens = JsonSerializer.Deserialize<TokenResponse>(json);
            return (string.IsNullOrWhiteSpace(tokens?.AccessToken) ? null : tokens, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warning("HytaleAuth", $"Token refresh exception: {ex.Message}");
            return (null, false);
        }
    }

    private void LoadSession()
    {
        _currentSession = TokenStore.Load(GetSessionFilePath());
        if (CurrentSession != null)
            Logger.Info("HytaleAuth", $"Restored session for {CurrentSession.Username}");
    }

    /// <summary>
    /// Saves current session to the active profile's folder.
    /// Use this after LoginAsync() when re-authenticating within an existing official profile
    /// </summary>
    public void SaveCurrentSession()
    {
        if (CurrentSession is { } session && TokenStore.Save(GetSessionFilePath(), session))
            SessionStateChanged?.Invoke();
    }

    /// <summary>
    /// Saves the current session to a specific profile's folder.
    /// Used when creating a new official profile to enable Hytale source access
    /// </summary>
    /// <param name="profile">The profile to save the session to</param>
    /// <returns>True if the session was saved successfully</returns>
    public bool SaveSessionToProfile(Profile profile)
    {
        if (CurrentSession is not { } session)
        {
            Logger.Warning("HytaleAuth", "Cannot save session: no current session");
            return false;
        }

        try
        {
            var profileDir = LauncherUtilities.GetProfileFolderPath(_appDir, profile, createIfMissing: true);
            var sessionPath = TokenStore.GetSessionFilePath(profileDir, _appDir);

            if (!TokenStore.Save(sessionPath, session))
                return false;

            SessionStateChanged?.Invoke();
            Logger.Success("HytaleAuth", $"Saved Hytale session to profile '{profile.Name}'");
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("HytaleAuth", $"Failed to save session to profile: {ex.Message}");
            return false;
        }
    }

    #endregion
}

#region Models

/// <summary>
/// Persisted auth session for Hytale account
/// </summary>
[JsonConverter(typeof(HytaleAuthSessionJsonConverter))]
public class HytaleAuthSession
{
    /// <summary>Access token used for authenticated API requests</summary>
    public string AccessToken { get; set; } = "";

    /// <summary>Refresh token used to renew the access token</summary>
    public string RefreshToken { get; set; } = "";

    /// <summary>Token expiration time in UTC</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>Game session token</summary>
    public string SessionToken { get; set; } = "";

    /// <summary>Identity token</summary>
    public string IdentityToken { get; set; } = "";

    /// <summary>Authenticated player name</summary>
    public string Username { get; set; } = "";

    /// <summary>Authenticated player UUID</summary>
    public string UUID { get; set; } = "";

    /// <summary>Authenticated account owner identifier</summary>
    public string AccountOwnerId { get; set; } = "";

    /// <summary>Available account profiles</summary>
    [JsonIgnore]
    public List<(string Username, string Uuid)> AccountProfiles { get; set; } = [];
}

internal sealed class HytaleAuthSessionJsonConverter : JsonConverter<HytaleAuthSession>
{
    /// <summary>Reads an authentication session from JSON</summary>
    /// <param name="reader">JSON reader positioned at the session object</param>
    /// <param name="typeToConvert">Session type being converted</param>
    /// <param name="options">Serializer options used for conversion</param>
    /// <returns>The deserialized authentication session</returns>
    public override HytaleAuthSession Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        return new HytaleAuthSession
        {
            AccessToken = GetString(root, "AccessToken", "access_token"),
            RefreshToken = GetString(root, "RefreshToken", "refresh_token"),
            ExpiresAt = GetDateTime(root, "ExpiresAt", "expires_at"),
            SessionToken = GetString(root, "SessionToken", "session_token"),
            IdentityToken = GetString(root, "IdentityToken", "identity_token"),
            Username = GetString(root, "Username", "username"),
            UUID = GetString(root, "UUID", "uuid"),
            AccountOwnerId = GetString(root, "AccountOwnerId", "account_owner_id")
        };
    }

    public override void Write(
        Utf8JsonWriter writer,
        HytaleAuthSession value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("AccessToken", value.AccessToken);
        writer.WriteString("RefreshToken", value.RefreshToken);
        writer.WriteString("ExpiresAt", value.ExpiresAt);
        writer.WriteString("SessionToken", value.SessionToken);
        writer.WriteString("IdentityToken", value.IdentityToken);
        writer.WriteString("Username", value.Username);
        writer.WriteString("UUID", value.UUID);
        writer.WriteString("AccountOwnerId", value.AccountOwnerId);
        writer.WriteEndObject();
    }

    private static string GetString(JsonElement root, string canonicalName, string legacyName)
        => FindProperty(root, canonicalName, legacyName)?.GetString() ?? "";

    private static DateTime GetDateTime(JsonElement root, string canonicalName, string legacyName)
        => FindProperty(root, canonicalName, legacyName) is { } value && value.TryGetDateTime(out var result)
            ? result
            : default;

    private static JsonElement? FindProperty(JsonElement root, string canonicalName, string legacyName)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, canonicalName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(property.Name, legacyName, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }
}

internal class TokenResponse
{
    [JsonPropertyName("access_token")]
    public string AccessToken { get; set; } = "";

    [JsonPropertyName("refresh_token")]
    public string RefreshToken { get; set; } = "";

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }
}

internal class ProfilesResponse
{
    [JsonPropertyName("owner")]
    public string Owner { get; set; } = "";

    [JsonPropertyName("profiles")]
    public List<ProfileEntry> Profiles { get; set; } = [];
}

internal class ProfileEntry
{
    [JsonPropertyName("uuid")]
    public string Uuid { get; set; } = "";

    [JsonPropertyName("username")]
    public string Username { get; set; } = "";
}

internal class HytaleProfile
{
    public string Username { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Owner { get; set; } = "";
}

internal class GameSessionResponse
{
    [JsonPropertyName("sessionToken")]
    public string SessionToken { get; set; } = "";

    [JsonPropertyName("identityToken")]
    public string IdentityToken { get; set; } = "";

    [JsonPropertyName("expiresAt")]
    public string ExpiresAt { get; set; } = "";
}

/// <summary>
/// Thrown when no game profiles are found in the Hytale account.
/// This is a non-critical warning because the user has no game profile yet
/// </summary>
public class HytaleNoProfileException : Exception
{
    /// <summary>
    /// Creates an exception for an account without game profiles
    /// </summary>
    /// <param name="message">The error message</param>
    public HytaleNoProfileException(string message) : base(message) { }
}

/// <summary>
/// Thrown when a general auth error occurs (network, HTTP status, etc.)
/// </summary>
public class HytaleAuthException : Exception
{
    /// <summary>Authentication service error category</summary>
    public string ErrorType { get; }

    /// <summary>
    /// Creates an exception for an authentication failure
    /// </summary>
    /// <param name="errorType">The stable authentication error category</param>
    /// <param name="message">The error message</param>
    public HytaleAuthException(string errorType, string message) : base(message)
    {
        ErrorType = errorType;
    }
}

#endregion
