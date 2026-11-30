using Bioma.Application.DTOs;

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

    public void ClearSession()
    {
        _profile = null;
        AuthToken = null;
        OnChange?.Invoke();
    }
}
