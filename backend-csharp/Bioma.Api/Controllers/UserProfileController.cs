using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Bioma.Api.Controllers;

/// <summary>
/// Contrôleur REST de l'Épique 1 : Utilisateurs &amp; Profil (US-01 à US-06).
/// </summary>
[ApiController]
[Route("api/users")]
public class UserProfileController : ControllerBase
{
    private readonly IUserProfileService _userService;

    public UserProfileController(IUserProfileService userService)
    {
        _userService = userService;
    }

    [HttpGet("/api/database/status")]
    public async Task<IActionResult> GetDatabaseStatus(CancellationToken ct)
    {
        var owner = Guid.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
        var profile = await _userService.GetProfileWithInventoryAsync(owner, ct);
        return profile == null ? NotFound() : Ok(new { profile.Id, profile.LastCloudSyncAt, profile.Stats.TotalCardsOwned });
    }

    /// <summary>
    /// US-02 : Créer un profil utilisateur afin d'avoir une identité unique dans le jeu.
    /// </summary>
    [HttpPost("register")]
    public async Task<ActionResult<AuthResponseDto>> Register(
        [FromBody] RegisterUserRequestDto request,
        CancellationToken ct = default)
    {
        var result = await _userService.RegisterAsync(request, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// US-01 : Se connecter de manière sécurisée afin de protéger son compte et ses cartes.
    /// </summary>
    [HttpPost("login")]
    public async Task<ActionResult<AuthResponseDto>> Login(
        [FromBody] LoginRequestDto request,
        CancellationToken ct = default)
    {
        var result = await _userService.LoginAsync(request, ct);
        return result.Success ? Ok(result) : Unauthorized(result);
    }

    /// <summary>
    /// Demander la réinitialisation du mot de passe par e-mail.
    /// </summary>
    [HttpPost("forgot-password")]
    public async Task<ActionResult<PasswordResetActionResultDto>> ForgotPassword(
        [FromBody] ForgotPasswordRequestDto request,
        CancellationToken ct = default)
    {
        var result = await _userService.RequestPasswordResetAsync(request, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// Valider un code ou un jeton de réinitialisation reçu par e-mail.
    /// </summary>
    [HttpPost("verify-password-reset")]
    public async Task<ActionResult<PasswordResetActionResultDto>> VerifyPasswordReset(
        [FromBody] VerifyPasswordResetRequestDto request,
        CancellationToken ct = default)
    {
        var result = await _userService.VerifyPasswordResetAsync(request, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// Définir un nouveau mot de passe après validation du code ou du lien e-mail.
    /// </summary>
    [HttpPost("reset-password")]
    public async Task<ActionResult<PasswordResetActionResultDto>> ResetPassword(
        [FromBody] ResetPasswordRequestDto request,
        CancellationToken ct = default)
    {
        var result = await _userService.ResetPasswordAsync(request, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>
    /// US-03 &amp; US-06 : Consulter son profil complet, son deck actif, son inventaire et ses statistiques globales.
    /// </summary>
    [HttpGet("{playerId:guid}")]
    public async Task<ActionResult<UserProfileDto>> GetProfile(Guid playerId, CancellationToken ct = default)
    {
        var profile = await _userService.GetProfileWithInventoryAsync(playerId, ct);
        return profile is null ? NotFound() : Ok(profile);
    }

    /// <summary>
    /// US-06 : Consulter ses statistiques globales (nombre de cartes, victoires) afin de suivre sa progression globale.
    /// </summary>
    [HttpGet("{playerId:guid}/stats")]
    public async Task<ActionResult<PlayerGlobalStatsDto>> GetGlobalStats(Guid playerId, CancellationToken ct = default)
    {
        var stats = await _userService.GetGlobalStatsAsync(playerId, ct);
        return stats is null ? NotFound() : Ok(stats);
    }

    /// <summary>
    /// US-05 : Modifier son avatar de profil afin de personnaliser son compte.
    /// </summary>
    [HttpPut("{playerId:guid}/avatar")]
    public async Task<ActionResult<UserProfileDto>> UpdateAvatar(
        Guid playerId,
        [FromBody] UpdateAvatarRequestDto request,
        CancellationToken ct = default)
    {
        var updated = await _userService.UpdateAvatarAsync(playerId, request.AvatarUrl, ct);
        return updated is null ? NotFound() : Ok(updated);
    }

    /// <summary>
    /// US-03 : Basculer une carte de l'inventaire dans ou hors du deck actif.
    /// </summary>
    [HttpPut("{playerId:guid}/deck/{playerCardId:guid}/toggle")]
    public async Task<ActionResult<UserProfileDto>> ToggleDeckCard(
        Guid playerId,
        Guid playerCardId,
        CancellationToken ct = default)
    {
        var updated = await _userService.ToggleCardInActiveDeckAsync(playerId, playerCardId, ct);
        return updated is null ? NotFound() : Ok(updated);
    }

    [HttpPut("{playerId:guid}/deck")]
    public async Task<ActionResult<UserProfileDto>> SetActiveDeck(
        Guid playerId,
        [FromBody] List<Guid> playerCardIds,
        CancellationToken ct = default)
    {
        var updated = await _userService.SetActiveDeckAsync(playerId, playerCardIds ?? new List<Guid>(), ct);
        return updated is null ? NotFound() : Ok(updated);
    }

    public record PushPreferenceBody(bool Enabled);

    /// <summary>US-66 : Activer ou désactiver les notifications push.</summary>
    [HttpPut("{playerId:guid}/notifications")]
    public async Task<ActionResult<UserProfileDto>> UpdateNotifications(
        Guid playerId,
        [FromBody] PushPreferenceBody body,
        CancellationToken ct = default)
    {
        var updated = await _userService.UpdatePushNotificationsAsync(playerId, body.Enabled, ct);
        return updated is null ? NotFound() : Ok(updated);
    }

    /// <summary>US-36 : Appliquer un soin virtuel quotidien (+XP et évolution éventuelle).</summary>
    [HttpPost("{playerId:guid}/cards/{playerCardId:guid}/care")]
    public async Task<ActionResult<CardCareResultDto>> GiveDailyCare(
        Guid playerId,
        Guid playerCardId,
        CancellationToken ct = default)
    {
        var result = await _userService.GiveDailyCareAsync(playerId, playerCardId, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    /// <summary>US-46 : Réveiller une carte au repos après fusion.</summary>
    [HttpPost("{playerId:guid}/cards/{playerCardId:guid}/wakeup")]
    public async Task<ActionResult<CardCareResultDto>> WakeUpCard(
        Guid playerId,
        Guid playerCardId,
        CancellationToken ct = default)
    {
        var result = await _userService.WakeUpRestedCardAsync(playerId, playerCardId, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    public record DeleteAccountBody(string Password);

    /// <summary>Suppression définitive du compte joueur après vérification du mot de passe.</summary>
    [HttpDelete("{playerId:guid}")]
    public async Task<IActionResult> DeleteAccount(
        Guid playerId,
        [FromBody] DeleteAccountBody body,
        CancellationToken ct = default)
    {
        var (success, message) = await _userService.DeleteAccountAsync(playerId, body?.Password ?? string.Empty, ct);
        return success ? Ok(new { success, message }) : BadRequest(new { success, message });
    }
}
