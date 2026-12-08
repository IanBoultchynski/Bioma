namespace Bioma.Domain.Entities;

/// <summary>
/// Jeton temporaire de réinitialisation de mot de passe (stocké uniquement sous forme hachée).
/// </summary>
public class PasswordResetToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PlayerId { get; set; }
    public PlayerProfile? Player { get; set; }

    /// <summary>Empreinte SHA-256 du jeton URL sécurisé.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>Empreinte SHA-256 du code de validation à 6 chiffres envoyé par e-mail.</summary>
    public string CodeHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public int FailedAttempts { get; set; }
}
