using System.Security.Claims;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Bioma.Api.Controllers;

/// <summary>
/// Endpoints « Cheat Test » permettant de tester rapidement chaque fonctionnalité via API REST / Swagger.
/// Désactivable via CheatTest:Enabled = false.
/// </summary>
[ApiController]
[Route("api/cheat")]
public sealed class CheatTestController : ControllerBase
{
    private readonly ICheatTestService _cheat;

    public CheatTestController(ICheatTestService cheat)
    {
        _cheat = cheat;
    }

    private Guid CurrentPlayerId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private ActionResult<CheatActionResultDto> GuardAndReturn(CheatActionResultDto result) =>
        !_cheat.IsEnabled ? NotFound(result) : (result.Success ? Ok(result) : BadRequest(result));

    [HttpGet("status")]
    public async Task<ActionResult<CheatTestStatusDto>> GetStatus(CancellationToken ct = default)
    {
        if (!_cheat.IsEnabled) return NotFound();
        return Ok(await _cheat.GetStatusAsync(ct));
    }

    public record QuickLoginBody(string Username = "TesteurA");
    public record GrantResourcesBody(int AddCurrency = 5000, int SetEnergy = 100, int AddXp = 500);

    [HttpPost("quick-login")]
    public async Task<ActionResult<CheatActionResultDto>> QuickLogin([FromBody] QuickLoginBody? body, CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.QuickLoginOrCreateTesterAsync(body?.Username ?? "TesteurA", ct));

    [HttpPost("switch/{playerId:guid}")]
    public async Task<ActionResult<CheatActionResultDto>> SwitchPlayer(Guid playerId, CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.QuickSwitchPlayerAsync(playerId, ct));

    [HttpPost("full-kit")]
    public async Task<ActionResult<CheatActionResultDto>> FullKit(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.ApplyFullTestKitAsync(CurrentPlayerId, ct));

    [HttpPost("resources")]
    public async Task<ActionResult<CheatActionResultDto>> GrantResources([FromBody] GrantResourcesBody? body, CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.GrantResourcesAsync(CurrentPlayerId, body?.AddCurrency ?? 5000, body?.SetEnergy ?? 100, body?.AddXp ?? 500, ct));

    [HttpPost("deck/fill")]
    public async Task<ActionResult<CheatActionResultDto>> FillDeck(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.FillActiveDeckAsync(CurrentPlayerId, ct));

    [HttpPost("gacha/refill-free")]
    public async Task<ActionResult<CheatActionResultDto>> RefillFreePulls(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.RefillFreePullsAsync(CurrentPlayerId, ct));

    [HttpPost("cards/all-biomes")]
    public async Task<ActionResult<CheatActionResultDto>> GrantAllBiomesPack(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.GrantAllBiomesCardPackAsync(CurrentPlayerId, ct));

    [HttpPost("cards/evolve-all")]
    public async Task<ActionResult<CheatActionResultDto>> EvolveAll(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.EvolveAllCardsToAdultAsync(CurrentPlayerId, ct));

    [HttpPost("cards/reset-care")]
    public async Task<ActionResult<CheatActionResultDto>> ResetCare(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.ResetDailyCareCooldownsAsync(CurrentPlayerId, ct));

    [HttpPost("cards/wake-all")]
    public async Task<ActionResult<CheatActionResultDto>> WakeAll(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.WakeUpAllRestedCardsAsync(CurrentPlayerId, ct));

    [HttpPost("cards/rest-one")]
    public async Task<ActionResult<CheatActionResultDto>> PutOneToRest(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.PutOneCardToRestAsync(CurrentPlayerId, ct));

    [HttpPost("laboratory/prepare")]
    public async Task<ActionResult<CheatActionResultDto>> PrepareLab(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.PrepareLaboratoryTestAsync(CurrentPlayerId, ct));

    [HttpPost("quiz/reset")]
    public async Task<ActionResult<CheatActionResultDto>> ResetQuiz(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.ResetDailyQuizQuotaAsync(CurrentPlayerId, ct));

    [HttpPost("expeditions/complete-all")]
    public async Task<ActionResult<CheatActionResultDto>> CompleteExpeditions(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.CompleteAllActiveExpeditionsAsync(CurrentPlayerId, ct));

    [HttpPost("expeditions/open-all-hotspots")]
    public async Task<ActionResult<CheatActionResultDto>> OpenAllHotspots(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.OpenAllHotspotsForCurrentSeasonAsync(ct));

    [HttpPost("expeditions/restore-seasons")]
    public async Task<ActionResult<CheatActionResultDto>> RestoreSeasons(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.RestoreDefaultHotspotSeasonsAsync(ct));

    [HttpPost("social/bot-friend")]
    public async Task<ActionResult<CheatActionResultDto>> EnsureBotFriend([FromQuery] bool autoAccept = true, CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.EnsureBotFriendAsync(CurrentPlayerId, autoAccept, ct));

    [HttpPost("social/incoming-trade")]
    public async Task<ActionResult<CheatActionResultDto>> TriggerIncomingTrade(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.TriggerIncomingTradeOfferAsync(CurrentPlayerId, ct));

    [HttpPost("social/incoming-gift")]
    public async Task<ActionResult<CheatActionResultDto>> TriggerIncomingGift(CancellationToken ct = default) =>
        GuardAndReturn(await _cheat.TriggerIncomingGiftAsync(CurrentPlayerId, ct));
}
