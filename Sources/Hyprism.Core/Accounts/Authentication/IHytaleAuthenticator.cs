// Copyright (C) 2026 Hyprism Launcher
// SPDX-License-Identifier: GPL-3.0-only

using Hyprism.Core.Models;

namespace Hyprism.Core.Accounts;

/// <summary>
/// Interface for Hytale OAuth 2.0 authentication service.
/// Handles login, logout, session management and token refresh
/// </summary>
public interface IHytaleAuthenticator
{
    /// <summary>
    /// Current authenticated session, if any
    /// </summary>
    HytaleAuthSession? CurrentSession { get; }

    /// <summary>
    /// Raised when a saved official session is invalidated or restored.
    /// </summary>
    event Action? SessionStateChanged;

    /// <summary>
    /// Checks whether an official profile needs sign-in. With no profile specified,
    /// checks whether official profiles exist and all of them need sign-in.
    /// </summary>
    /// <param name="profile">The official profile to check, or null to check all official profiles.</param>
    /// <returns>True when the requested profile or the official download source requires sign-in.</returns>
    bool RequiresSignIn(Profile? profile = null);

    /// <summary>
    /// Initiates an OAuth 2.0 login flow with PKCE. The host presents the generated authorization URI
    /// </summary>
    /// <param name="authorizationUriPresenter">Host callback that opens the authorization URI and reports whether the operating system accepted it</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Authenticated session, or null if login failed/cancelled</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="authorizationUriPresenter"/> is <see langword="null"/></exception>
    Task<HytaleAuthSession?> LoginAsync(
        AuthUriPresenter authorizationUriPresenter,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Logs out the current user and clears session data
    /// </summary>
    void Logout();

    /// <summary>
    /// Gets a valid session, refreshing tokens if needed
    /// </summary>
    /// <returns>Valid session, or null if not authenticated</returns>
    Task<HytaleAuthSession?> GetValidSessionAsync();

    /// <summary>
    /// Forces a token refresh regardless of expiration
    /// </summary>
    /// <returns>True if refresh succeeded</returns>
    Task<bool> ForceRefreshAsync();

    /// <summary>
    /// Ensures a fresh session is available for game launch.
    /// Automatically refreshes tokens if close to expiration
    /// </summary>
    /// <returns>Fresh session, or null if authentication failed</returns>
    Task<HytaleAuthSession?> EnsureFreshSessionForLaunchAsync();

    /// <summary>
    /// Reloads session data when switching profiles
    /// </summary>
    void ReloadSessionForCurrentProfile();

    /// <summary>
    /// Gets a valid session from any official profile (not just the active one).
    /// Used for fetching version info when the current profile may not be official
    /// </summary>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Valid session from any official profile, or null if none available</returns>
    Task<HytaleAuthSession?> GetValidOfficialSessionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the current session to the active profile's folder.
    /// Use this after LoginAsync() when re-authenticating within an existing official profile
    /// </summary>
    void SaveCurrentSession();

    /// <summary>
    /// Saves the current session to a specific profile's folder.
    /// Used when creating a new official profile to enable Hytale source access
    /// </summary>
    /// <param name="profile">The profile to save the session to</param>
    /// <returns>True if the session was saved successfully</returns>
    bool SaveSessionToProfile(Profile profile);
}
