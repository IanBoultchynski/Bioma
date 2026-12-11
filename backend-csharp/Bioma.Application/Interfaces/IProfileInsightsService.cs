using Bioma.Application.DTOs;

namespace Bioma.Application.Interfaces;

/// <summary>
/// Profil enrichi : progression de collection par biome et par rareté, espèces débloquées en expédition,
/// historique d'expéditions, et profil public des amis (lecture seule).
/// </summary>
public interface IProfileInsightsService
{
    Task<ProfileInsightsDto> GetInsightsAsync(Guid playerId, CancellationToken ct = default);

    /// <summary>
    /// Profil d'un autre joueur, visible seulement par ses amis (ou par lui-même).
    /// </summary>
    Task<PublicProfileResultDto> GetPublicProfileAsync(Guid viewerId, Guid targetPlayerId, CancellationToken ct = default);
}
