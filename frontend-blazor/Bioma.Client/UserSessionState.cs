using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;

namespace Bioma.Client;

/// <summary>
/// État de session de l'utilisateur connecté dans l'application Blazor.
/// </summary>
public class UserSessionState
{
    private UserProfileDto? _profile;
    public UserProfileDto? CurrentProfile => _profile != null &&
        Bioma.Infrastructure.Services.UserProfileService.ValidateAuthToken(AuthToken ?? "", out var owner, out _)
        && owner == _profile.Id ? _profile : null;
    public Guid PlayerId => CurrentProfile?.Id ?? throw new UnauthorizedAccessException();
    public string? AuthToken { get; private set; }

    public bool IsAuthenticated => CurrentProfile is not null;

    public event Action? OnChange;
    public event Action? OnRequestTutorial;

    public void RequestTutorial() => OnRequestTutorial?.Invoke();

    public void SetSession(UserProfileDto profile, string? token = null)
    {
        if (!Bioma.Infrastructure.Services.UserProfileService.ValidateAuthToken(token ?? AuthToken ?? "", out var owner, out _)
            || owner != profile.Id) throw new UnauthorizedAccessException();
        _profile = profile;
        if (token is not null)
        {
            AuthToken = token;
        }
        OnChange?.Invoke();
    }

    public async Task<UserProfileDto?> RefreshProfileAsync(IUserProfileService userService, CancellationToken ct = default)
    {
        if (!IsAuthenticated) return null;
        var updated = await userService.GetProfileWithInventoryAsync(PlayerId, ct);
        if (updated is not null)
        {
            SetSession(updated, AuthToken);
        }
        return updated;
    }

    public void ClearSession()
    {
        _profile = null;
        AuthToken = null;
        OnChange?.Invoke();
    }
}
