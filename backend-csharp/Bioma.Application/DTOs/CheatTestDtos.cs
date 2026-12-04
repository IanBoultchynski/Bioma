namespace Bioma.Application.DTOs;

/// <summary>
/// Résultat d'une action Cheat / Test (mode test de toutes les fonctionnalités Bioma).
/// </summary>
public record CheatActionResultDto(
    bool Success,
    string Message,
    UserProfileDto? UpdatedProfile = null,
    string? AuthToken = null,
    Guid? RelatedPlayerId = null
);

public record CheatPlayerSummaryDto(
    Guid Id,
    string Username,
    int Level,
    int VirtualCurrency,
    int Energy,
    int CardCount,
    int AdultCount,
    int ActiveExpeditionsCount
);

public record CheatTestStatusDto(
    bool Enabled,
    string CurrentSeasonLabel,
    int TotalHotspots,
    int OpenHotspots,
    List<CheatPlayerSummaryDto> Players,
    Guid? BotFriendId,
    string? BotFriendUsername
);
