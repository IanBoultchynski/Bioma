using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Épique 6 : Règles unifiées de progression, évolution Juvénile -> Adulte (+25% stats),
/// finition Polaroïd évolutive et récupération du repos post-fusion (US-32 à US-36, US-46).
/// </summary>
public sealed class ProgressionService : IProgressionService
{
    public const int EvolutionXpThreshold = 100;
    public const int MaxActiveDeckSize = 8;
    public static readonly TimeSpan DailyCareCooldown = TimeSpan.FromHours(20);
    public static readonly TimeSpan FusionRestDuration = TimeSpan.FromHours(2);

    public bool GrantCardExperience(PlayerCard card, int xpGain) => ApplyCardExperience(card, xpGain);

    public static bool ApplyCardExperience(PlayerCard card, int xpGain)
    {
        if (xpGain <= 0) return false;

        card.ExperiencePoints += xpGain;
        card.Level = Math.Max(card.Level, 1 + (card.ExperiencePoints / 100));

        if (card.Stage == LifeStage.Juvenile && card.ExperiencePoints >= EvolutionXpThreshold)
        {
            card.Stage = LifeStage.Adulte;
            card.CurrentAttack = (int)Math.Ceiling(card.CurrentAttack * 1.25);
            card.CurrentDefense = (int)Math.Ceiling(card.CurrentDefense * 1.25);
            card.CurrentSpeed = (int)Math.Ceiling(card.CurrentSpeed * 1.25);
            card.PolaroidFinish = UpgradePolaroidFinish(card.PolaroidFinish);
            return true;
        }

        return false;
    }

    public static string UpgradePolaroidFinish(string? currentFinish) => (currentFinish ?? "Standard") switch
    {
        "Standard" => "Or",
        "Bronze" => "Or",
        "Or" => "Holographique",
        "Holographique" => "Holographique",
        _ => "Or"
    };

    public static bool AutoRefreshRestState(PlayerCard card, DateTimeOffset nowUtc)
    {
        if (card.State == CardState.AuRepos && card.RestUntil.HasValue && card.RestUntil.Value <= nowUtc)
        {
            card.State = CardState.Disponible;
            card.RestUntil = null;
            return true;
        }
        return false;
    }

    public static void ApplyPlayerExperience(PlayerProfile player, int xpGain)
    {
        if (xpGain <= 0) return;
        player.ExperiencePoints += xpGain;
        player.Level = Math.Max(player.Level, 1 + (player.ExperiencePoints / 100));
    }

    public static double ComputeWinRate(int victories, int defeats)
    {
        int totalMatches = victories + defeats;
        return totalMatches > 0
            ? Math.Round((double)victories / totalMatches * 100.0, 1)
            : 0.0;
    }
}
