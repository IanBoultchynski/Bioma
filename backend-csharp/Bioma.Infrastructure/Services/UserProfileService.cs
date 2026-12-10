using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Domain.Entities;
using Bioma.Domain.Enums;
using Bioma.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Bioma.Infrastructure.Services;

/// <summary>
/// Implémentation complète de l'Épique 1 : Utilisateurs &amp; Profil (US-01 à US-06).
/// - US-01 : Connexion sécurisée (hachage PBKDF2-SHA256 100k itérations + jeton signé HMAC-SHA256 avec expiration)
/// - US-02 : Création d'un profil utilisateur avec identité unique directement sur Supabase (validation regex, email, mot de passe fort)
/// - US-03 : Consultation et gestion du deck actif et de l'inventaire complet des cartes
/// - US-04 : Sauvegarde et restauration Cloud fonctionnelle (connexion authentifiée à la base partagée)
/// - US-05 : Modification de l'avatar de profil (import fichier, URL ou emblèmes botaniques)
/// - US-06 : Consultation des statistiques globales (nombre de cartes, victoires, taux de victoire, Elo)
/// </summary>
public class UserProfileService : IUserProfileService
{
    private const string LegacyUnsplashAvatar = "https://images.unsplash.com/photo-1534528741775-53994a69daeb";
    private const int DefaultPbkdf2Iterations = 100_000;
    private static readonly Regex UsernameRegex = new(@"^[a-zA-Z0-9_.-]{3,30}$", RegexOptions.Compiled);
    private static readonly HashSet<string> ReservedUsernames = new(StringComparer.OrdinalIgnoreCase)
        { "admin", "administrator", "root", "system", "bioma", "moderator", "support", "Ian", "Arfaoumo" };
    private static readonly byte[] LocalSigningKey = RandomNumberGenerator.GetBytes(32);
    private static byte[] TokenSecret => Environment.GetEnvironmentVariable("BIOMA_SIGNING_KEY") is { Length: >= 32 } key
        ? Encoding.UTF8.GetBytes(key) : LocalSigningKey;

    // Hash factice pour neutraliser les attaques par analyse temporelle (timing attacks) sur les comptes inexistants
    private static readonly string DummyHash = HashPassword("BiomaSafetyDummyPassword2026!");
    private static readonly TimeSpan PasswordResetLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PasswordResetCooldown = TimeSpan.FromSeconds(60);
    private const int MaxResetVerificationAttempts = 5;

    private readonly BiomaDbContext _db;
    private readonly TimeProvider _clock;
    private readonly IEmailSender? _emailSender;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UserProfileService(BiomaDbContext db, TimeProvider? clock = null, IEmailSender? emailSender = null)
    {
        _db = db;
        _clock = clock ?? TimeProvider.System;
        _emailSender = emailSender;
    }

    public static string BuildDefaultAvatarSvg(string username)
    {
        string clean = string.IsNullOrWhiteSpace(username) ? "B" : username.Trim();
        string initials = clean.Length >= 2
            ? clean[..2].ToUpperInvariant()
            : clean[..1].ToUpperInvariant();
        string escapedInitials = Uri.EscapeDataString(initials);

        return $"data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg' width='160' height='160' viewBox='0 0 160 160'><defs><radialGradient id='bg' cx='35%' cy='30%' r='75%'><stop offset='0%' stop-color='%231F3E2F'/><stop offset='100%' stop-color='%230A1711'/></radialGradient><linearGradient id='glow' x1='0' y1='0' x2='1' y2='1'><stop offset='0%' stop-color='%23E5C77A'/><stop offset='100%' stop-color='%2358B77E'/></linearGradient></defs><circle cx='80' cy='80' r='77' fill='url(%23bg)' stroke='url(%23glow)' stroke-width='2.5'/><circle cx='80' cy='80' r='68' fill='none' stroke='%23ffffff' stroke-width='1' stroke-dasharray='4,4' opacity='0.25'/><text x='80' y='93' text-anchor='middle' fill='%23F4F1E8' font-family='sans-serif' font-weight='700' font-size='42' letter-spacing='2'>{escapedInitials}</text><path d='M74 122 C74 116 80 114 86 114 C86 120 80 126 74 122 Z' fill='%2358B77E'/></svg>";
    }

    private static (bool IsValid, string ErrorMessage) ValidatePasswordStrength(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 8)
        {
            return (false, "Le mot de passe doit comporter au moins 8 caractères pour sécuriser votre compte.");
        }

        if (password.Length > 128)
        {
            return (false, "Le mot de passe ne peut pas dépasser 128 caractères.");
        }

        bool hasUpper = password.Any(char.IsUpper);
        bool hasLower = password.Any(char.IsLower);
        bool hasDigit = password.Any(char.IsDigit);
        bool hasSpecial = password.Any(ch => !char.IsLetterOrDigit(ch));

        if (!hasUpper || !hasLower || (!hasDigit && !hasSpecial))
        {
            return (false, "Le mot de passe doit contenir au moins une lettre majuscule, une lettre minuscule et un chiffre ou symbole.");
        }

        return (true, string.Empty);
    }

    private static bool IsValidEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@') || !email.Contains('.'))
        {
            return false;
        }

        try
        {
            var addr = new MailAddress(email);
            return addr.Address.Equals(email, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async Task<AuthResponseDto> RegisterAsync(RegisterUserRequestDto request, CancellationToken ct = default)
    {
        var username = request.Username?.Trim() ?? string.Empty;
        var email = request.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        var password = request.Password ?? string.Empty;

        // 1. Validation stricte du pseudonyme
        if (string.IsNullOrWhiteSpace(username) || username.Length < 3 || username.Length > 30)
        {
            return new AuthResponseDto(false, "Le pseudonyme doit contenir entre 3 et 30 caractères.", null, null);
        }

        if (!UsernameRegex.IsMatch(username))
        {
            return new AuthResponseDto(false, "Le pseudonyme ne peut contenir que des lettres, chiffres, tirets (-) et points.", null, null);
        }

        if (ReservedUsernames.Contains(username))
        {
            return new AuthResponseDto(false, $"Le pseudonyme « {username} » est réservé par le système.", null, null);
        }

        // 2. Validation de l'adresse e-mail
        if (string.IsNullOrWhiteSpace(email) || email.Length > 128 || !IsValidEmail(email))
        {
            return new AuthResponseDto(false, "Veuillez saisir une adresse e-mail valide (ex: explorateur@bioma.fr).", null, null);
        }

        // 3. Validation de la robustesse du mot de passe
        var pwdValidation = ValidatePasswordStrength(password);
        if (!pwdValidation.IsValid)
        {
            return new AuthResponseDto(false, pwdValidation.ErrorMessage, null, null);
        }

        // 4. Vérification de l'unicité directement en base Supabase (PostgreSQL)
        bool usernameTaken = await _db.Players.AnyAsync(
            p => p.Username.ToLower() == username.ToLower(), ct);
        if (usernameTaken)
        {
            return new AuthResponseDto(false, $"Le pseudonyme « {username} » est déjà utilisé par un autre explorateur.", null, null);
        }

        bool emailTaken = await _db.Players.AnyAsync(
            p => p.Email.ToLower() == email, ct);
        if (emailTaken)
        {
            return new AuthResponseDto(false, $"L'adresse e-mail « {email} » est déjà associée à un compte.", null, null);
        }

        var now = DateTimeOffset.UtcNow;
        var avatar = string.IsNullOrWhiteSpace(request.AvatarUrl)
            ? BuildDefaultAvatarSvg(username)
            : request.AvatarUrl.Trim();

        // 5. Création du profil joueur vierge avec jetons de bienvenue (US-02)
        var newPlayer = new PlayerProfile
        {
            Id = Guid.NewGuid(),
            Username = username,
            Email = email,
            PasswordHash = HashPassword(password),
            AvatarUrl = avatar,
            VirtualCurrency = 0,
            ExperiencePoints = 0,
            Level = 1,
            Energy = 100,
            EloRating = 1000,
            TotalVictories = 0,
            TotalDefeats = 0,
            PushNotificationsEnabled = true,
            CreatedAt = now,
            LastCloudSyncAt = now
        };

        try
        {
            _db.Players.Add(newPlayer);
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            _db.Entry(newPlayer).State = EntityState.Detached;
            return new AuthResponseDto(false, "Ce pseudonyme ou cette adresse e-mail est déjà enregistré sur la base de données.", null, null);
        }

        var profileDto = await GetProfileWithInventoryAsync(newPlayer.Id, ct);
        var token = GenerateAuthToken(newPlayer.Id, newPlayer.Username);

        return new AuthResponseDto(
            true,
            $"Profil « {newPlayer.Username} » créé et enregistré avec succès en base !",
            token,
            profileDto
        );
    }

    public async Task<AuthResponseDto> LoginAsync(LoginRequestDto request, CancellationToken ct = default)
    {
        var identifier = request.UsernameOrEmail?.Trim() ?? string.Empty;
        var password = request.Password ?? string.Empty;

        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrWhiteSpace(password))
        {
            return new AuthResponseDto(false, "Veuillez renseigner votre identifiant et votre mot de passe.", null, null);
        }

        var lowerId = identifier.ToLowerInvariant();

        // Recherche du joueur sur Supabase par son pseudonyme ou son adresse e-mail
        var player = await _db.Players.FirstOrDefaultAsync(
            p => p.Username.ToLower() == lowerId || p.Email.ToLower() == lowerId, ct);

        // Exécute toujours une passe PBKDF2 pour éviter l'analyse temporelle (timing attacks)
        bool passwordMatches = player is not null
            ? VerifyPassword(password, player.PasswordHash)
            : VerifyPassword(password, DummyHash);

        if (player is null || !passwordMatches || (BiomaDbSeeder.IsDemoPlayer(player.Id)
            && (!string.Equals(Environment.GetEnvironmentVariable("BIOMA_DEMO_PASSWORD"), password, StringComparison.Ordinal)
                || !_db.Database.IsSqlite())))
        {
            return new AuthResponseDto(false, "Identifiants incorrects. Vérifiez votre pseudonyme/e-mail et votre mot de passe.", null, null);
        }

        if (string.IsNullOrWhiteSpace(player.AvatarUrl) || player.AvatarUrl.StartsWith(LegacyUnsplashAvatar, StringComparison.OrdinalIgnoreCase))
        {
            player.AvatarUrl = BuildDefaultAvatarSvg(player.Username);
        }

        // US-04 : Horodatage de synchronisation Cloud en base Supabase
        player.LastCloudSyncAt = DateTimeOffset.UtcNow;
        await _db.SaveChangesAsync(ct);

        var profileDto = await GetProfileWithInventoryAsync(player.Id, ct);
        var token = GenerateAuthToken(player.Id, player.Username);

        return new AuthResponseDto(
            true,
            $"Connexion sécurisée réussie sur Supabase. Bon retour, {player.Username} !",
            token,
            profileDto
        );
    }

    public async Task<PasswordResetActionResultDto> RequestPasswordResetAsync(
        ForgotPasswordRequestDto request,
        CancellationToken ct = default)
    {
        var email = request.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(email) || email.Length > 128 || !IsValidEmail(email))
        {
            return new PasswordResetActionResultDto(
                false,
                "Veuillez saisir une adresse e-mail valide (ex. explorateur@bioma.fr).");
        }

        const string genericSuccessMessage =
            "Si un compte est associé à cette adresse e-mail, un code et un lien de réinitialisation viennent d'être envoyés.";

        var player = await _db.Players.FirstOrDefaultAsync(
            p => p.Email.ToLower() == email, ct);

        if (player is null || BiomaDbSeeder.IsDemoPlayer(player.Id))
        {
            return new PasswordResetActionResultDto(true, genericSuccessMessage);
        }

        if (_emailSender is null)
        {
            return new PasswordResetActionResultDto(
                false,
                "Le service d'envoi d'e-mail est indisponible pour le moment. Réessayez plus tard.");
        }

        var now = _clock.GetUtcNow();

        var latestToken = await _db.PasswordResetTokens
            .Where(t => t.PlayerId == player.Id && t.UsedAt == null)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (latestToken is not null && (now - latestToken.CreatedAt) < PasswordResetCooldown)
        {
            int remainingSeconds = Math.Max(1, (int)Math.Ceiling((PasswordResetCooldown - (now - latestToken.CreatedAt)).TotalSeconds));
            return new PasswordResetActionResultDto(
                false,
                $"Un e-mail vient déjà d'être envoyé. Patientez {remainingSeconds} seconde(s) avant de réessayer.",
                remainingSeconds);
        }

        // Invalide les anciens jetons non utilisés du joueur
        var activeTokens = await _db.PasswordResetTokens
            .Where(t => t.PlayerId == player.Id && t.UsedAt == null)
            .ToListAsync(ct);
        foreach (var old in activeTokens)
        {
            old.UsedAt = now;
        }

        string rawToken = GenerateUrlSafeToken(32);
        string rawCode = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

        var resetEntity = new PasswordResetToken
        {
            Id = Guid.NewGuid(),
            PlayerId = player.Id,
            TokenHash = ComputeSha256Hex(rawToken),
            CodeHash = ComputeSha256Hex(rawCode),
            CreatedAt = now,
            ExpiresAt = now.Add(PasswordResetLifetime),
            FailedAttempts = 0
        };

        _db.PasswordResetTokens.Add(resetEntity);
        await _db.SaveChangesAsync(ct);

        string resetUrl = BuildPasswordResetUrl(request.ResetBaseUrl, rawToken);
        bool sent = await _emailSender.SendPasswordResetEmailAsync(
            player.Email,
            player.Username,
            rawCode,
            resetUrl,
            (int)PasswordResetLifetime.TotalMinutes,
            ct);

        if (!sent)
        {
            resetEntity.UsedAt = _clock.GetUtcNow();
            await _db.SaveChangesAsync(ct);
            return new PasswordResetActionResultDto(
                false,
                "Impossible d'envoyer l'e-mail de réinitialisation pour le moment. Vérifiez la configuration SMTP ou réessayez plus tard.");
        }

        return new PasswordResetActionResultDto(true, genericSuccessMessage);
    }

    public async Task<PasswordResetActionResultDto> VerifyPasswordResetAsync(
        VerifyPasswordResetRequestDto request,
        CancellationToken ct = default)
    {
        var (token, _, errorMessage) = await ValidateResetCredentialAsync(request.Email, request.Code, request.Token, ct);
        if (token is null)
        {
            return new PasswordResetActionResultDto(false, errorMessage);
        }

        return new PasswordResetActionResultDto(
            true,
            "Validation réussie. Vous pouvez maintenant définir votre nouveau mot de passe.");
    }

    public async Task<PasswordResetActionResultDto> ResetPasswordAsync(
        ResetPasswordRequestDto request,
        CancellationToken ct = default)
    {
        var newPassword = request.NewPassword ?? string.Empty;
        var confirmPassword = request.ConfirmPassword ?? string.Empty;

        if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
        {
            return new PasswordResetActionResultDto(
                false,
                "Les deux mots de passe ne correspondent pas.");
        }

        var pwdValidation = ValidatePasswordStrength(newPassword);
        if (!pwdValidation.IsValid)
        {
            return new PasswordResetActionResultDto(false, pwdValidation.ErrorMessage);
        }

        var (token, player, errorMessage) = await ValidateResetCredentialAsync(request.Email, request.Code, request.Token, ct);
        if (token is null || player is null)
        {
            return new PasswordResetActionResultDto(false, errorMessage);
        }

        var now = _clock.GetUtcNow();
        player.PasswordHash = HashPassword(newPassword);
        player.LastCloudSyncAt = now;

        // Marque tous les jetons ouverts du joueur comme utilisés (usage unique strict)
        var openTokens = await _db.PasswordResetTokens
            .Where(t => t.PlayerId == player.Id && t.UsedAt == null)
            .ToListAsync(ct);
        foreach (var open in openTokens)
        {
            open.UsedAt = now;
        }

        await _db.SaveChangesAsync(ct);

        return new PasswordResetActionResultDto(
            true,
            "Votre mot de passe a été réinitialisé avec succès. Vous pouvez maintenant vous connecter.");
    }

    private async Task<(PasswordResetToken? Token, PlayerProfile? Player, string ErrorMessage)> ValidateResetCredentialAsync(
        string? email,
        string? code,
        string? rawToken,
        CancellationToken ct)
    {
        var now = _clock.GetUtcNow();

        // Mode 1 : validation via le lien reçu par e-mail (?token=...)
        if (!string.IsNullOrWhiteSpace(rawToken))
        {
            string tokenHash = ComputeSha256Hex(rawToken.Trim());
            var byToken = await _db.PasswordResetTokens
                .Include(t => t.Player)
                .FirstOrDefaultAsync(t => t.TokenHash == tokenHash, ct);

            if (byToken is null || byToken.Player is null || byToken.UsedAt is not null || byToken.ExpiresAt <= now || byToken.FailedAttempts >= MaxResetVerificationAttempts)
            {
                return (null, null, "Ce lien de réinitialisation est invalide ou a expiré. Veuillez faire une nouvelle demande.");
            }

            return (byToken, byToken.Player, string.Empty);
        }

        // Mode 2 : validation via l'adresse e-mail et le code à 6 chiffres reçu par e-mail
        var cleanEmail = email?.Trim().ToLowerInvariant() ?? string.Empty;
        var cleanCode = new string((code ?? string.Empty).Where(char.IsDigit).ToArray());

        if (string.IsNullOrWhiteSpace(cleanEmail) || !IsValidEmail(cleanEmail))
        {
            return (null, null, "Veuillez saisir une adresse e-mail valide.");
        }

        if (cleanCode.Length != 6)
        {
            return (null, null, "Veuillez saisir le code de validation à 6 chiffres reçu par e-mail.");
        }

        var player = await _db.Players.FirstOrDefaultAsync(p => p.Email.ToLower() == cleanEmail, ct);
        if (player is null)
        {
            return (null, null, "Code invalide ou expiré. Vérifiez le code reçu par e-mail ou demandez-en un nouveau.");
        }

        var activeToken = await _db.PasswordResetTokens
            .Where(t => t.PlayerId == player.Id && t.UsedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (activeToken is null)
        {
            return (null, null, "Code invalide ou expiré. Veuillez demander un nouveau code par e-mail.");
        }

        string candidateHash = ComputeSha256Hex(cleanCode);
        bool matches = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(candidateHash),
            Encoding.ASCII.GetBytes(activeToken.CodeHash));

        if (!matches)
        {
            activeToken.FailedAttempts++;
            if (activeToken.FailedAttempts >= MaxResetVerificationAttempts)
            {
                activeToken.UsedAt = now;
                await _db.SaveChangesAsync(ct);
                return (null, null, "Trop de tentatives incorrectes. Ce code a été invalidé, veuillez en demander un nouveau.");
            }

            await _db.SaveChangesAsync(ct);
            int remaining = MaxResetVerificationAttempts - activeToken.FailedAttempts;
            return (null, null, $"Code de validation incorrect ({remaining} essai{(remaining > 1 ? "s" : "")} restant{(remaining > 1 ? "s" : "")}).");
        }

        return (activeToken, player, string.Empty);
    }

    private static string GenerateUrlSafeToken(int byteCount)
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(byteCount))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string ComputeSha256Hex(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash);
    }

    private static string BuildPasswordResetUrl(string? resetBaseUrl, string rawToken)
    {
        string relative = $"/reinitialiser-mot-de-passe?token={Uri.EscapeDataString(rawToken)}";
        if (!string.IsNullOrWhiteSpace(resetBaseUrl)
            && Uri.TryCreate(resetBaseUrl.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return $"{uri.GetLeftPart(UriPartial.Authority)}{relative}";
        }

        return relative;
    }

    public async Task<List<UserProfileSummaryDto>> GetAllProfilesAsync(CancellationToken ct = default)
    {
        return await _db.Players
            .AsNoTracking()
            .Include(p => p.InventoryCards)
            .OrderByDescending(p => p.Level)
            .ThenBy(p => p.Username)
            .Select(p => new UserProfileSummaryDto(
                p.Id,
                p.Username,
                p.Email,
                string.IsNullOrWhiteSpace(p.AvatarUrl) || p.AvatarUrl.StartsWith(LegacyUnsplashAvatar)
                    ? BuildDefaultAvatarSvg(p.Username)
                    : p.AvatarUrl,
                p.Level,
                p.VirtualCurrency,
                p.InventoryCards.Count,
                p.TotalVictories
            ))
            .ToListAsync(ct);
    }

    public async Task<UserProfileDto?> GetProfileWithInventoryAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await GetProfileWithInventoryCoreAsync(playerId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<UserProfileDto?> GetProfileWithInventoryCoreAsync(Guid playerId, CancellationToken ct = default)
    {
        var player = await _db.Players
            .AsNoTracking()
            .Include(p => p.InventoryCards)
                .ThenInclude(pc => pc.SpeciesCard)
            .FirstOrDefaultAsync(p => p.Id == playerId, ct);

        if (player is null)
        {
            return null;
        }

        string avatarUrl = ResolveAvatarUrl(player.AvatarUrl, player.Username);

        var inventoryDtos = player.InventoryCards
            .OrderByDescending(pc => pc.IsInActiveDeck)
            .ThenByDescending(pc => pc.Level)
            .ThenByDescending(pc => pc.AcquiredAt)
            .Select(MapToPlayerCardDto)
            .ToList();

        var activeDeckDtos = inventoryDtos
            .Where(c => c.IsInActiveDeck)
            .ToList();

        var stats = BuildGlobalStats(player, player.InventoryCards);

        return new UserProfileDto(
            player.Id,
            player.Username,
            player.Email,
            avatarUrl,
            player.PushNotificationsEnabled,
            player.CreatedAt,
            player.LastCloudSyncAt,
            stats,
            activeDeckDtos,
            inventoryDtos
        );
    }

    public async Task<PlayerGlobalStatsDto?> GetGlobalStatsAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var player = await _db.Players
                .AsNoTracking()
                .Include(p => p.InventoryCards)
                .FirstOrDefaultAsync(p => p.Id == playerId, ct);

            return player is null ? null : BuildGlobalStats(player, player.InventoryCards);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UserProfileDto?> UpdateAvatarAsync(Guid playerId, string newAvatarUrl, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
            if (player is null)
            {
                return null;
            }

            player.AvatarUrl = string.IsNullOrWhiteSpace(newAvatarUrl)
                ? BuildDefaultAvatarSvg(player.Username)
                : newAvatarUrl.Trim();
            player.LastCloudSyncAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);

            return await GetProfileWithInventoryCoreAsync(playerId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UserProfileDto?> ToggleCardInActiveDeckAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var playerCard = await _db.PlayerCards
                .FirstOrDefaultAsync(pc => pc.Id == playerCardId && pc.PlayerId == playerId, ct);

            var player = await _db.Players
                .Include(p => p.InventoryCards)
                .FirstOrDefaultAsync(p => p.Id == playerId, ct);

            if (playerCard is null || player is null)
            {
                return null;
            }

            var now = _clock.GetUtcNow();
            ProgressionService.AutoRefreshRestState(playerCard, now);

            if (!playerCard.IsInActiveDeck)
            {
                if (playerCard.State != CardState.Disponible)
                {
                    return await GetProfileWithInventoryCoreAsync(playerId, ct);
                }

                int activeCount = player.InventoryCards.Count(c => c.IsInActiveDeck && c.State == CardState.Disponible);
                bool duplicateSpecies = player.InventoryCards.Any(c =>
                    c.IsInActiveDeck && c.State == CardState.Disponible && c.SpeciesCardId == playerCard.SpeciesCardId);
                if (activeCount >= ProgressionService.MaxActiveDeckSize || duplicateSpecies)
                {
                    return await GetProfileWithInventoryCoreAsync(playerId, ct);
                }
            }

            playerCard.IsInActiveDeck = !playerCard.IsInActiveDeck;
            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            return await GetProfileWithInventoryCoreAsync(playerId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UserProfileDto?> SetActiveDeckAsync(
        Guid playerId,
        IReadOnlyList<Guid> playerCardIds,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var player = await _db.Players
                .Include(p => p.InventoryCards)
                .FirstOrDefaultAsync(p => p.Id == playerId, ct);

            if (player is null) return null;

            var now = _clock.GetUtcNow();
            foreach (var card in player.InventoryCards)
            {
                ProgressionService.AutoRefreshRestState(card, now);
            }

            var requested = (playerCardIds ?? Array.Empty<Guid>())
                .Distinct()
                .Take(ProgressionService.MaxActiveDeckSize)
                .ToHashSet();

            var usedSpecies = new HashSet<Guid>();
            int equippedCount = 0;
            foreach (var card in player.InventoryCards)
            {
                bool shouldEquip = requested.Contains(card.Id)
                    && card.State == CardState.Disponible
                    && equippedCount < ProgressionService.MaxActiveDeckSize
                    && !usedSpecies.Contains(card.SpeciesCardId);

                card.IsInActiveDeck = shouldEquip;
                if (shouldEquip)
                {
                    equippedCount++;
                    usedSpecies.Add(card.SpeciesCardId);
                }
            }

            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            return await GetProfileWithInventoryCoreAsync(playerId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public const int TotalPlayerDecks = 8;
    private static string PlayerDecksOpKey(Guid playerId) => $"player-decks/{playerId}";

    public async Task<PlayerDecksStateDto> GetPlayerDecksAsync(Guid playerId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var player = await _db.Players
                .AsNoTracking()
                .Include(p => p.InventoryCards)
                .FirstOrDefaultAsync(p => p.Id == playerId, ct);

            if (player is null)
            {
                return BuildDefaultDecksState(Array.Empty<PlayerCard>());
            }

            var op = await _db.PlayerOperations.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == PlayerDecksOpKey(playerId), ct);

            if (op is not null && !string.IsNullOrWhiteSpace(op.Payload))
            {
                try
                {
                    var parsed = System.Text.Json.JsonSerializer.Deserialize<PlayerDecksStateDto>(op.Payload);
                    if (parsed is not null)
                    {
                        return NormalizeDecksState(parsed, player.InventoryCards);
                    }
                }
                catch { }
            }

            return BuildDefaultDecksState(player.InventoryCards);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(PlayerDecksStateDto Decks, UserProfileDto? Profile)> SavePlayerDecksAsync(
        Guid playerId,
        int activeDeckIndex,
        List<PlayerDeckSlotDto> decks,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var player = await _db.Players
                .Include(p => p.InventoryCards)
                .FirstOrDefaultAsync(p => p.Id == playerId, ct);

            if (player is null)
            {
                return (BuildDefaultDecksState(Array.Empty<PlayerCard>()), null);
            }

            var now = _clock.GetUtcNow();
            foreach (var card in player.InventoryCards)
            {
                ProgressionService.AutoRefreshRestState(card, now);
            }

            var normalized = NormalizeDecksState(new PlayerDecksStateDto(activeDeckIndex, decks), player.InventoryCards);
            var activeIds = normalized.Decks[normalized.ActiveDeckIndex].CardIds
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToHashSet();

            foreach (var card in player.InventoryCards)
            {
                card.IsInActiveDeck = activeIds.Contains(card.Id) && card.State == CardState.Disponible;
            }

            string key = PlayerDecksOpKey(playerId);
            string json = System.Text.Json.JsonSerializer.Serialize(normalized);
            var existingOp = await _db.PlayerOperations.FirstOrDefaultAsync(x => x.Id == key, ct);
            if (existingOp is null)
            {
                _db.PlayerOperations.Add(new PlayerOperation { Id = key, Payload = json });
            }
            else
            {
                existingOp.Payload = json;
            }

            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            var profile = await GetProfileWithInventoryCoreAsync(playerId, ct);
            return (normalized, profile);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PlayerDecksStateDto BuildDefaultDecksState(IEnumerable<PlayerCard> inventory)
    {
        var activeCards = inventory
            .Where(c => c.IsInActiveDeck && c.State == CardState.Disponible)
            .GroupBy(c => c.SpeciesCardId)
            .Select(g => g.First())
            .Take(ProgressionService.MaxActiveDeckSize)
            .ToList();

        var decks = new List<PlayerDeckSlotDto>(TotalPlayerDecks);
        for (int i = 0; i < TotalPlayerDecks; i++)
        {
            var slots = new List<Guid?>(ProgressionService.MaxActiveDeckSize);
            for (int s = 0; s < ProgressionService.MaxActiveDeckSize; s++)
            {
                slots.Add(i == 0 && s < activeCards.Count ? activeCards[s].Id : null);
            }
            decks.Add(new PlayerDeckSlotDto(i, $"Deck {i + 1}", slots));
        }

        return new PlayerDecksStateDto(0, decks);
    }

    private static PlayerDecksStateDto NormalizeDecksState(PlayerDecksStateDto raw, IEnumerable<PlayerCard> inventory)
    {
        var byId = inventory.ToDictionary(c => c.Id);
        int activeIdx = Math.Clamp(raw.ActiveDeckIndex, 0, TotalPlayerDecks - 1);
        var result = new List<PlayerDeckSlotDto>(TotalPlayerDecks);

        for (int i = 0; i < TotalPlayerDecks; i++)
        {
            var src = raw.Decks is not null && i < raw.Decks.Count ? raw.Decks[i] : null;
            string name = string.IsNullOrWhiteSpace(src?.Name) ? $"Deck {i + 1}" : src.Name.Trim();
            if (name.Length > 28) name = name[..28];

            var slots = new List<Guid?>(ProgressionService.MaxActiveDeckSize);
            var usedCards = new HashSet<Guid>();
            var usedSpecies = new HashSet<Guid>();

            for (int s = 0; s < ProgressionService.MaxActiveDeckSize; s++)
            {
                Guid? cid = src?.CardIds is not null && s < src.CardIds.Count ? src.CardIds[s] : null;
                if (cid.HasValue
                    && byId.TryGetValue(cid.Value, out var pc)
                    && pc.State == CardState.Disponible
                    && usedCards.Add(pc.Id)
                    && usedSpecies.Add(pc.SpeciesCardId))
                {
                    slots.Add(pc.Id);
                }
                else
                {
                    slots.Add(null);
                }
            }

            result.Add(new PlayerDeckSlotDto(i, name, slots));
        }

        return new PlayerDecksStateDto(activeIdx, result);
    }

    public async Task<UserProfileDto?> UpdatePushNotificationsAsync(Guid playerId, bool enabled, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
            if (player is null) return null;

            player.PushNotificationsEnabled = enabled;
            player.LastCloudSyncAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);

            return await GetProfileWithInventoryCoreAsync(playerId, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CardCareResultDto> GiveDailyCareAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var playerCard = await _db.PlayerCards
                .Include(pc => pc.SpeciesCard)
                .FirstOrDefaultAsync(pc => pc.Id == playerCardId && pc.PlayerId == playerId, ct);

            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);

            if (playerCard is null || player is null)
            {
                return new CardCareResultDto(false, "Carte ou joueur introuvable.", false, null);
            }

            var now = _clock.GetUtcNow();
            ProgressionService.AutoRefreshRestState(playerCard, now);

            if (playerCard.State != CardState.Disponible)
            {
                return new CardCareResultDto(
                    false,
                    $"Impossible de soigner cette carte tant qu'elle est en état « {playerCard.State} ».",
                    false,
                    await GetProfileWithInventoryCoreAsync(playerId, ct));
            }

            // US-36 : Cooldown quotidien strict sur les soins virtuels
            if (playerCard.LastDailyCareAt.HasValue && (now - playerCard.LastDailyCareAt.Value) < ProgressionService.DailyCareCooldown)
            {
                var remaining = ProgressionService.DailyCareCooldown - (now - playerCard.LastDailyCareAt.Value);
                return new CardCareResultDto(
                    false,
                    $"Cet animal a déjà reçu ses soins quotidiens. Prochain soin disponible dans {Math.Max(1, (int)Math.Ceiling(remaining.TotalHours))}h.",
                    false,
                    await GetProfileWithInventoryCoreAsync(playerId, ct));
            }

            const int careXp = 35;
            const int careCost = 25;
            if (player.VirtualCurrency < careCost)
            {
                return new CardCareResultDto(
                    false,
                    $"Crédits insuffisants ({careCost} crédits requis pour soigner une carte, vous avez {player.VirtualCurrency}).",
                    false,
                    await GetProfileWithInventoryCoreAsync(playerId, ct));
            }

            player.VirtualCurrency -= careCost;
            player.Energy = Math.Min(100, player.Energy + 10);
            playerCard.LastDailyCareAt = now;
            bool evolved = ProgressionService.ApplyCardExperience(playerCard, careXp);

            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            var updated = await GetProfileWithInventoryCoreAsync(playerId, ct);
            string name = playerCard.SpeciesCard?.CommonName ?? "Votre créature";
            string msg = evolved
                ? $"{name} a reçu +{careXp} XP (-{careCost} crédits) et évolue au stade Adulte ! (+25% stats, finition Polaroïd {playerCard.PolaroidFinish})"
                : $"Soin quotidien appliqué à {name} (+{careXp} XP, +10 énergie, -{careCost} crédits · {playerCard.ExperiencePoints % 100}/100 XP).";

            return new CardCareResultDto(true, msg, evolved, updated);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<CardCareResultDto> WakeUpRestedCardAsync(Guid playerId, Guid playerCardId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var tx = await PlayerTransactions.BeginAsync(_db, playerId, ct);
            var playerCard = await _db.PlayerCards
                .Include(pc => pc.SpeciesCard)
                .FirstOrDefaultAsync(pc => pc.Id == playerCardId && pc.PlayerId == playerId, ct);
            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);

            if (playerCard is null || player is null)
            {
                return new CardCareResultDto(false, "Carte ou joueur introuvable.", false, null);
            }

            if (playerCard.State != CardState.AuRepos)
            {
                return new CardCareResultDto(true, "Cette carte est déjà disponible.", false, await GetProfileWithInventoryCoreAsync(playerId, ct));
            }

            var now = _clock.GetUtcNow();
            const int instantRecoveryCost = 30;
            bool restExpired = !playerCard.RestUntil.HasValue || playerCard.RestUntil.Value <= now;
            if (!restExpired)
            {
                if (player.VirtualCurrency < instantRecoveryCost)
                {
                    return new CardCareResultDto(
                        false,
                        $"Repos en cours. Patientez ou dépensez {instantRecoveryCost} crédits pour un soin tonifiant immédiat.",
                        false,
                        await GetProfileWithInventoryCoreAsync(playerId, ct));
                }
                player.VirtualCurrency -= instantRecoveryCost;
            }

            playerCard.State = CardState.Disponible;
            playerCard.RestUntil = null;
            player.LastCloudSyncAt = now;
            await _db.SaveChangesAsync(ct);
            if (tx is not null) await tx.CommitAsync(ct);

            string cardName = playerCard.SpeciesCard?.CommonName ?? "Votre animal";
            return new CardCareResultDto(
                true,
                restExpired
                    ? $"{cardName} a terminé son repos et est de nouveau disponible !"
                    : $"{cardName} a récupéré immédiatement grâce au soin tonifiant (-{instantRecoveryCost} crédits) !",
                false,
                await GetProfileWithInventoryCoreAsync(playerId, ct));
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            iterations: DefaultPbkdf2Iterations,
            HashAlgorithmName.SHA256,
            outputLength: 32);

        return $"PBKDF2${DefaultPbkdf2Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool VerifyPassword(string password, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(storedHash) || string.IsNullOrEmpty(password))
        {
            return false;
        }

        if (storedHash.StartsWith("PBKDF2$", StringComparison.Ordinal))
        {
            var parts = storedHash.Split('$');
            int iterations;
            byte[] salt;
            byte[] expectedHash;

            if (parts.Length == 4 && int.TryParse(parts[1], out iterations))
            {
                // Format moderne sécurisé : PBKDF2$100000$salt$hash
                salt = Convert.FromBase64String(parts[2]);
                expectedHash = Convert.FromBase64String(parts[3]);
            }
            else if (parts.Length == 3)
            {
                // Format historique rétrosupporté : PBKDF2$salt$hash (10 000 itérations)
                iterations = 10_000;
                salt = Convert.FromBase64String(parts[1]);
                expectedHash = Convert.FromBase64String(parts[2]);
            }
            else
            {
                return false;
            }

            byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password),
                salt,
                iterations: iterations,
                HashAlgorithmName.SHA256,
                outputLength: expectedHash.Length);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }

        return false;
    }

    internal static string GenerateAuthToken(Guid playerId, string username)
    {
        var issuedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var expiresAt = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds();
        var data = $"{playerId}:{username}:{issuedAt}:{expiresAt}";
        var signature = Convert.ToHexString(HMACSHA256.HashData(TokenSecret, Encoding.UTF8.GetBytes(data)));
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{data}:{signature}"));
    }

    public static bool ValidateAuthToken(string token, out Guid playerId, out string username)
    {
        playerId = Guid.Empty;
        username = string.Empty;

        if (string.IsNullOrWhiteSpace(token)) return false;

        try
        {
            var raw = Encoding.UTF8.GetString(Convert.FromBase64String(token));
            var parts = raw.Split(':');
            if (parts.Length != 5) return false;

            var idStr = parts[0];
            var userStr = parts[1];
            var data = string.Join(":", parts, 0, 4);
            var actualSig = HMACSHA256.HashData(TokenSecret, Encoding.UTF8.GetBytes(data));
            if (!CryptographicOperations.FixedTimeEquals(actualSig, Convert.FromHexString(parts[4]))
                || !long.TryParse(parts[3], out var expiresAt)
                || DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= expiresAt) return false;

            if (Guid.TryParse(idStr, out playerId))
            {
                username = userStr;
                return true;
            }
        }
        catch
        {
            // Format invalide
        }

        return false;
    }

    private static PlayerGlobalStatsDto BuildGlobalStats(PlayerProfile player, ICollection<PlayerCard> cards)
    {
        int totalCards = cards.Count;
        int uniqueSpecies = cards.Select(c => c.SpeciesCardId).Distinct().Count();
        int activeDeck = cards.Count(c => c.IsInActiveDeck);
        int adultCards = cards.Count(c => c.Stage == LifeStage.Adulte);
        double winRate = ProgressionService.ComputeWinRate(player.TotalVictories, player.TotalDefeats);

        return new PlayerGlobalStatsDto(
            totalCards,
            uniqueSpecies,
            activeDeck,
            adultCards,
            player.TotalVictories,
            player.TotalDefeats,
            winRate,
            player.EloRating,
            player.Level,
            player.ExperiencePoints,
            player.VirtualCurrency,
            player.Energy,
            player.LastCloudSyncAt
        );
    }

    public static string ResolveAvatarUrl(string? avatarUrl, string username) =>
        string.IsNullOrWhiteSpace(avatarUrl) || avatarUrl.StartsWith(LegacyUnsplashAvatar, StringComparison.OrdinalIgnoreCase)
            ? BuildDefaultAvatarSvg(username)
            : avatarUrl;

    private static PlayerCardDto MapToPlayerCardDto(PlayerCard pc) =>
        CardMappingHelpers.MapToPlayerCardDto(pc);

    /// <summary>
    /// Supprime définitivement le compte joueur et toutes ses données associées après vérification du mot de passe.
    /// </summary>
    public async Task<(bool Success, string Message)> DeleteAccountAsync(Guid playerId, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return (false, "Veuillez saisir votre mot de passe pour confirmer la suppression du compte.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            var player = await _db.Players.FirstOrDefaultAsync(p => p.Id == playerId, ct);
            if (player is null)
            {
                return (false, "Compte introuvable.");
            }

            if (!VerifyPassword(password, player.PasswordHash))
            {
                return (false, "Mot de passe incorrect. La suppression du compte a été annulée.");
            }

            await using var tx = _db.Database.IsRelational()
                ? await _db.Database.BeginTransactionAsync(ct)
                : null;

            var playerCardIds = await _db.PlayerCards
                .Where(pc => pc.PlayerId == playerId)
                .Select(pc => pc.Id)
                .ToListAsync(ct);

            // 1. Socles 3D appartenant au joueur ou exposant l'une de ses cartes
            if (playerCardIds.Count > 0)
            {
                await CardMappingHelpers.ClearPedestalsForCardsAsync(_db, playerCardIds, ct);
            }
            var ownPedestals = await _db.ShowcasePedestals
                .Where(sp => sp.OwnerPlayerId == playerId)
                .ToListAsync(ct);
            if (ownPedestals.Count > 0) _db.ShowcasePedestals.RemoveRange(ownPedestals);

            // 2. Enchères (mises du joueur + annonces du joueur + annonces portant sur ses cartes)
            var ownListings = await _db.AuctionListings
                .Include(a => a.Bids)
                .Where(a => a.SellerPlayerId == playerId || (playerCardIds.Count > 0 && playerCardIds.Contains(a.PlayerCardId)))
                .ToListAsync(ct);
            foreach (var listing in ownListings)
            {
                if (listing.Bids.Count > 0) _db.AuctionBids.RemoveRange(listing.Bids);
            }
            if (ownListings.Count > 0) _db.AuctionListings.RemoveRange(ownListings);

            var ownBids = await _db.AuctionBids
                .Where(b => b.BidderPlayerId == playerId)
                .ToListAsync(ct);
            if (ownBids.Count > 0) _db.AuctionBids.RemoveRange(ownBids);

            // 3. Échanges & Amitiés
            var trades = await _db.TradeOffers
                .Where(t => t.SenderPlayerId == playerId
                            || t.ReceiverPlayerId == playerId
                            || (playerCardIds.Count > 0 && (playerCardIds.Contains(t.OfferedPlayerCardId)
                                || (t.RequestedPlayerCardId.HasValue && playerCardIds.Contains(t.RequestedPlayerCardId.Value)))))
                .ToListAsync(ct);
            if (trades.Count > 0) _db.TradeOffers.RemoveRange(trades);

            var friendships = await _db.Friendships
                .Where(f => f.RequesterPlayerId == playerId || f.AddresseePlayerId == playerId)
                .ToListAsync(ct);
            if (friendships.Count > 0) _db.Friendships.RemoveRange(friendships);

            // 4. Tirages, Expéditions, Fusions, Captures, Quiz, Combats & Jetons reset
            var pulls = await _db.GachaPulls
                .Where(g => g.PlayerId == playerId || (playerCardIds.Count > 0 && playerCardIds.Contains(g.PlayerCardId)))
                .ToListAsync(ct);
            if (pulls.Count > 0) _db.GachaPulls.RemoveRange(pulls);

            var expeditions = await _db.Expeditions
                .Where(e => e.PlayerId == playerId || (playerCardIds.Count > 0 && playerCardIds.Contains(e.PlayerCardId)))
                .ToListAsync(ct);
            if (expeditions.Count > 0) _db.Expeditions.RemoveRange(expeditions);

            var fusions = await _db.LaboratoryFusions
                .Where(f => f.PlayerId == playerId)
                .ToListAsync(ct);
            if (fusions.Count > 0) _db.LaboratoryFusions.RemoveRange(fusions);

            var captures = await _db.CaptureAttempts
                .Where(c => c.PlayerId == playerId)
                .ToListAsync(ct);
            if (captures.Count > 0) _db.CaptureAttempts.RemoveRange(captures);

            var quizAttempts = await _db.QuizAttempts
                .Where(q => q.PlayerId == playerId)
                .ToListAsync(ct);
            if (quizAttempts.Count > 0) _db.QuizAttempts.RemoveRange(quizAttempts);

            var battles = await _db.BattleMatches
                .Where(b => b.PlayerAId == playerId || b.PlayerBId == playerId)
                .ToListAsync(ct);
            if (battles.Count > 0) _db.BattleMatches.RemoveRange(battles);

            var resetTokens = await _db.PasswordResetTokens
                .Where(t => t.PlayerId == playerId)
                .ToListAsync(ct);
            if (resetTokens.Count > 0) _db.PasswordResetTokens.RemoveRange(resetTokens);

            // 5. Opérations persistantes liées au joueur (decks, préférences, verrous idempotence)
            string pidStr = playerId.ToString();
            var playerOps = await _db.PlayerOperations
                .Where(o => o.Id.Contains(pidStr))
                .ToListAsync(ct);
            if (playerOps.Count > 0) _db.PlayerOperations.RemoveRange(playerOps);

            // 6. Cartes du joueur puis profil
            var cards = await _db.PlayerCards
                .Where(pc => pc.PlayerId == playerId)
                .ToListAsync(ct);
            if (cards.Count > 0) _db.PlayerCards.RemoveRange(cards);

            _db.Players.Remove(player);
            await _db.SaveChangesAsync(ct);

            if (tx is not null)
            {
                await tx.CommitAsync(ct);
            }

            return (true, "Votre compte a été supprimé définitivement.");
        }
        finally
        {
            _gate.Release();
        }
    }
}
