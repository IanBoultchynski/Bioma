using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Bioma.Infrastructure.Data;
using Bioma.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Bioma.Tests;

public class UserProfileServiceTests
{
    private static (UserProfileService UserService, BiomaGameService GameService) CreateServices(string dbName)
    {
        var options = new DbContextOptionsBuilder<BiomaDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var db = new BiomaDbContext(options);
        BiomaDbSeeder.SeedAsync(db, demo: false, syncCatalogue: false).GetAwaiter().GetResult();

        var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        return (new UserProfileService(db), new BiomaGameService(db, httpClient));
    }

    [Fact]
    public async Task US02_RegisterAsync_CreatesEmptyUniqueProfile_AndRejectsDuplicates()
    {
        var (service, _) = CreateServices(nameof(US02_RegisterAsync_CreatesEmptyUniqueProfile_AndRejectsDuplicates));

        var registerReq = new RegisterUserRequestDto("AigleRoyal99", "aigle@bioma.fr", "SecretPass123!");
        var response = await service.RegisterAsync(registerReq);

        Assert.True(response.Success);
        Assert.NotNull(response.AuthToken);
        Assert.NotNull(response.Profile);
        Assert.Equal("AigleRoyal99", response.Profile!.Username);
        Assert.Empty(response.Profile.Inventory);
        Assert.Equal(0, response.Profile.Stats.TotalCardsOwned);
        Assert.Equal(0, response.Profile.Stats.TotalVictories);

        // Un doublon de pseudo doit être refusé pour garantir l'identité unique (US-02)
        var duplicate = await service.RegisterAsync(new RegisterUserRequestDto("AigleRoyal99", "autre@bioma.fr", "SecretPass123!"));
        Assert.False(duplicate.Success);

        // Un doublon d'email doit être refusé
        var duplicateEmail = await service.RegisterAsync(new RegisterUserRequestDto("AutrePseudo", "aigle@bioma.fr", "SecretPass123!"));
        Assert.False(duplicateEmail.Success);
    }

    [Fact]
    public async Task US02_RegisterAsync_RejectsInvalidInputs_AndEnforcesSecurityRules()
    {
        var (service, _) = CreateServices(nameof(US02_RegisterAsync_RejectsInvalidInputs_AndEnforcesSecurityRules));

        // Mot de passe trop court (< 8 car)
        var shortPwd = await service.RegisterAsync(new RegisterUserRequestDto("SecUser1", "sec1@bioma.fr", "Pass1!"));
        Assert.False(shortPwd.Success);
        Assert.Contains("8 caractères", shortPwd.Message);

        // Mot de passe sans majuscule
        var noUpper = await service.RegisterAsync(new RegisterUserRequestDto("SecUser2", "sec2@bioma.fr", "secret123!"));
        Assert.False(noUpper.Success);

        // Mot de passe sans chiffre ni symbole
        var noDigit = await service.RegisterAsync(new RegisterUserRequestDto("SecUser3", "sec3@bioma.fr", "SecretPassword"));
        Assert.False(noDigit.Success);

        // Pseudo avec caractères interdits (espaces ou balises)
        var badUser = await service.RegisterAsync(new RegisterUserRequestDto("Bad User<script>", "sec4@bioma.fr", "SecretPass123!"));
        Assert.False(badUser.Success);

        // Pseudo réservé
        var reserved = await service.RegisterAsync(new RegisterUserRequestDto("admin", "admin@bioma.fr", "SecretPass123!"));
        Assert.False(reserved.Success);

        // Email invalide
        var badEmail = await service.RegisterAsync(new RegisterUserRequestDto("ValidUser", "not-an-email", "SecretPass123!"));
        Assert.False(badEmail.Success);
    }

    [Fact]
    public async Task US01_LoginAsync_ValidatesSecurePasswordHash_AndRejectsWrongPassword()
    {
        var (service, _) = CreateServices(nameof(US01_LoginAsync_ValidatesSecurePasswordHash_AndRejectsWrongPassword));

        await service.RegisterAsync(new RegisterUserRequestDto("JoueurTest", "joueur@bioma.fr", "MonMotDePasse123!"));

        // Connexion par pseudo
        var validLogin = await service.LoginAsync(new LoginRequestDto("JoueurTest", "MonMotDePasse123!"));
        Assert.True(validLogin.Success);
        Assert.NotNull(validLogin.AuthToken);
        Assert.NotNull(validLogin.Profile);

        // Connexion par email (insensible à la casse)
        var emailLogin = await service.LoginAsync(new LoginRequestDto("JOUEUR@BIOMA.FR", "MonMotDePasse123!"));
        Assert.True(emailLogin.Success);

        // Mauvais mot de passe rejeté
        var wrongLogin = await service.LoginAsync(new LoginRequestDto("JoueurTest", "MauvaisMotDePasse123!"));
        Assert.False(wrongLogin.Success);
        Assert.Null(wrongLogin.AuthToken);

        // Joueur inexistant rejeté proprement
        var unknownLogin = await service.LoginAsync(new LoginRequestDto("Inconnu123", "MonMotDePasse123!"));
        Assert.False(unknownLogin.Success);
    }

    [Fact]
    public async Task US03_US04_US05_US06_ProfileDeckAvatarCloudSyncAndGlobalStats_WorkEndToEnd()
    {
        var (userService, gameService) = CreateServices(nameof(US03_US04_US05_US06_ProfileDeckAvatarCloudSyncAndGlobalStats_WorkEndToEnd));

        var reg = await userService.RegisterAsync(new RegisterUserRequestDto("ExplorateurReel", "reel@bioma.fr", "BiomaPass123!"));
        Assert.True(reg.Success);
        var playerId = reg.Profile!.Id;

        // Capture/enregistrement d'une vraie observation pour ce joueur
        var obs = new ExternalObservationDto(
            "gbif-101",
            "GBIF",
            "Lynx lynx",
            "Lynx boréal",
            "Felidae",
            "Animalia",
            46.5,
            6.2,
            "Jura, France",
            "2026-11-09",
            "https://images.unsplash.com/photo-1546182990-dffeafbe841d?auto=format&fit=crop&w=600&q=80"
        );
        await gameService.SaveObservationToBackOfficeAsync(obs, playerId);

        // US-03 & US-06 : Consultation de l'inventaire et des statistiques globales
        var profile = await userService.GetProfileWithInventoryAsync(playerId);
        Assert.NotNull(profile);
        Assert.Single(profile!.Inventory);
        Assert.Empty(profile.ActiveDeck);
        Assert.Equal(1, profile.Stats.TotalCardsOwned);

        // US-03 : Ajouter la carte au deck actif
        var cardId = profile.Inventory[0].Id;
        var afterToggle = await userService.ToggleCardInActiveDeckAsync(playerId, cardId);
        Assert.NotNull(afterToggle);
        Assert.Single(afterToggle!.ActiveDeck);

        // US-05 : Modifier l'avatar du profil
        const string newAvatar = "https://example.com/custom-avatar.png";
        var afterAvatar = await userService.UpdateAvatarAsync(playerId, newAvatar);
        Assert.NotNull(afterAvatar);
        Assert.Equal(newAvatar, afterAvatar!.AvatarUrl);

        // US-04 : Synchronisation Cloud et Restauration multi-appareil
        var (secondDevice, _) = CreateServices(nameof(US03_US04_US05_US06_ProfileDeckAvatarCloudSyncAndGlobalStats_WorkEndToEnd));
        var restored = await secondDevice.LoginAsync(new("ExplorateurReel", "BiomaPass123!"));
        Assert.Equal(newAvatar, restored.Profile!.AvatarUrl);
        Assert.True(restored.Success);
        Assert.NotNull(restored.Profile);
        Assert.Single(restored.Profile!.Inventory);
        Assert.Single(restored.Profile.ActiveDeck);
    }

    private sealed class CapturingEmailSender : IEmailSender
    {
        public bool IsConfigured => true;
        public List<(string To, string Username, string Code, string ResetUrl, int ExpiresInMinutes)> Sent { get; } = new();

        public Task<bool> SendPasswordResetEmailAsync(
            string toEmail,
            string username,
            string verificationCode,
            string resetUrl,
            int expiresInMinutes,
            CancellationToken ct = default)
        {
            Sent.Add((toEmail, username, verificationCode, resetUrl, expiresInMinutes));
            return Task.FromResult(true);
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private static (UserProfileService Service, CapturingEmailSender Mailer, ManualTimeProvider Clock) CreateResetServices(string dbName)
    {
        var options = new DbContextOptionsBuilder<BiomaDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var db = new BiomaDbContext(options);
        BiomaDbSeeder.SeedAsync(db, demo: false, syncCatalogue: false).GetAwaiter().GetResult();

        var clock = new ManualTimeProvider();
        var mailer = new CapturingEmailSender();
        return (new UserProfileService(db, clock, mailer), mailer, clock);
    }

    [Fact]
    public async Task PasswordReset_ByEmailCode_ValidatesUpdatesPassword_AndPreventsReuse()
    {
        var (service, mailer, _) = CreateResetServices(nameof(PasswordReset_ByEmailCode_ValidatesUpdatesPassword_AndPreventsReuse));
        await service.RegisterAsync(new RegisterUserRequestDto("CamilleReset", "camille@bioma.fr", "OldPass123!"));

        var reqResult = await service.RequestPasswordResetAsync(new ForgotPasswordRequestDto("camille@bioma.fr", "https://bioma.example.com"));
        Assert.True(reqResult.Success);
        Assert.Single(mailer.Sent);
        var sent = mailer.Sent[0];
        Assert.Equal("camille@bioma.fr", sent.To);
        Assert.Equal(6, sent.Code.Length);
        Assert.StartsWith("https://bioma.example.com/reinitialiser-mot-de-passe?token=", sent.ResetUrl);

        // Mauvais code refusé
        var badCode = await service.VerifyPasswordResetAsync(new VerifyPasswordResetRequestDto("camille@bioma.fr", "000000", null));
        if (sent.Code != "000000") Assert.False(badCode.Success);

        // Bon code validé
        var validCode = await service.VerifyPasswordResetAsync(new VerifyPasswordResetRequestDto("camille@bioma.fr", sent.Code, null));
        Assert.True(validCode.Success);

        // Confirmation différente refusée
        var mismatch = await service.ResetPasswordAsync(new ResetPasswordRequestDto("camille@bioma.fr", sent.Code, null, "NewPass456!", "OtherPass456!"));
        Assert.False(mismatch.Success);

        // Réinitialisation valide
        var resetOk = await service.ResetPasswordAsync(new ResetPasswordRequestDto("camille@bioma.fr", sent.Code, null, "NewPass456!", "NewPass456!"));
        Assert.True(resetOk.Success);

        // L'ancien mot de passe échoue et le nouveau fonctionne
        Assert.False((await service.LoginAsync(new LoginRequestDto("camille@bioma.fr", "OldPass123!"))).Success);
        Assert.True((await service.LoginAsync(new LoginRequestDto("camille@bioma.fr", "NewPass456!"))).Success);

        // Le code déjà utilisé ne peut pas être réutilisé
        var reuse = await service.ResetPasswordAsync(new ResetPasswordRequestDto("camille@bioma.fr", sent.Code, null, "AnotherPass789!", "AnotherPass789!"));
        Assert.False(reuse.Success);
    }

    [Fact]
    public async Task PasswordReset_ByLinkToken_ExpiresAfter15Minutes_AndWorksWhenFresh()
    {
        var (service, mailer, clock) = CreateResetServices(nameof(PasswordReset_ByLinkToken_ExpiresAfter15Minutes_AndWorksWhenFresh));
        await service.RegisterAsync(new RegisterUserRequestDto("LucasToken", "lucas@bioma.fr", "InitPass123!"));

        await service.RequestPasswordResetAsync(new ForgotPasswordRequestDto("lucas@bioma.fr", "https://bioma.example.com"));
        var firstToken = Uri.UnescapeDataString(mailer.Sent[0].ResetUrl.Split("token=", 2)[1]);

        Assert.True((await service.VerifyPasswordResetAsync(new VerifyPasswordResetRequestDto(null, null, firstToken))).Success);

        // Après 16 minutes, le lien doit être expiré
        clock.Advance(TimeSpan.FromMinutes(16));
        Assert.False((await service.VerifyPasswordResetAsync(new VerifyPasswordResetRequestDto(null, null, firstToken))).Success);
        Assert.False((await service.ResetPasswordAsync(new ResetPasswordRequestDto(null, null, firstToken, "FreshPass123!", "FreshPass123!"))).Success);

        // Nouvelle demande après expiration
        await service.RequestPasswordResetAsync(new ForgotPasswordRequestDto("lucas@bioma.fr", "https://bioma.example.com"));
        var secondToken = Uri.UnescapeDataString(mailer.Sent[1].ResetUrl.Split("token=", 2)[1]);

        var ok = await service.ResetPasswordAsync(new ResetPasswordRequestDto(null, null, secondToken, "FreshPass123!", "FreshPass123!"));
        Assert.True(ok.Success);
        Assert.True((await service.LoginAsync(new LoginRequestDto("LucasToken", "FreshPass123!"))).Success);
    }

    [Fact]
    public async Task PasswordReset_EnforcesAntiEnumeration_Cooldown_AndMaxAttempts()
    {
        var (service, mailer, clock) = CreateResetServices(nameof(PasswordReset_EnforcesAntiEnumeration_Cooldown_AndMaxAttempts));
        await service.RegisterAsync(new RegisterUserRequestDto("NoraSecu", "nora@bioma.fr", "SafePass123!"));

        // Compte inexistant : réponse générique sans envoi d'e-mail
        var unknown = await service.RequestPasswordResetAsync(new ForgotPasswordRequestDto("inexistant@bioma.fr"));
        Assert.True(unknown.Success);
        Assert.Empty(mailer.Sent);

        // Demande réelle + cooldown de 60 secondes
        var first = await service.RequestPasswordResetAsync(new ForgotPasswordRequestDto("nora@bioma.fr"));
        Assert.True(first.Success);
        Assert.Single(mailer.Sent);

        var tooFast = await service.RequestPasswordResetAsync(new ForgotPasswordRequestDto("nora@bioma.fr"));
        Assert.False(tooFast.Success);
        Assert.True(tooFast.RetryAfterSeconds > 0);

        // 5 mauvais codes invalident définitivement le jeton
        var realCode = mailer.Sent[0].Code;
        var wrongCode = realCode == "111111" ? "222222" : "111111";
        for (int i = 0; i < 5; i++)
        {
            var attempt = await service.VerifyPasswordResetAsync(new VerifyPasswordResetRequestDto("nora@bioma.fr", wrongCode, null));
            Assert.False(attempt.Success);
        }

        // Même avec le vrai code ensuite, le jeton est verrouillé
        var locked = await service.VerifyPasswordResetAsync(new VerifyPasswordResetRequestDto("nora@bioma.fr", realCode, null));
        Assert.False(locked.Success);

        // Après 61 secondes, une nouvelle demande est acceptée
        clock.Advance(TimeSpan.FromSeconds(61));
        var retry = await service.RequestPasswordResetAsync(new ForgotPasswordRequestDto("nora@bioma.fr"));
        Assert.True(retry.Success);
        Assert.Equal(2, mailer.Sent.Count);
    }
}
