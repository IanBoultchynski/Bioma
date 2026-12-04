using System.Security.Claims;
using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Bioma.Api.Controllers;

[ApiController]
[Route("api/capture")]
public sealed class CaptureController : ControllerBase
{
    private readonly ICaptureIrlService _captureService;

    public CaptureController(ICaptureIrlService captureService)
    {
        _captureService = captureService;
    }

    private Guid CurrentPlayerId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost("identify")]
    public async Task<ActionResult<CapturePhotoResultDto>> Identify(
        [FromBody] CapturePhotoRequestDto request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var effectiveReq = request with
        {
            PlayerId = CurrentPlayerId,
            ClientRequestId = string.IsNullOrWhiteSpace(request.ClientRequestId) ? idempotencyKey : request.ClientRequestId
        };
        var result = await _captureService.IdentifyAndCaptureAsync(effectiveReq, ct);
        return Ok(result);
    }

    [HttpPost("sync")]
    public async Task<ActionResult<OfflineCaptureSyncResultDto>> SyncOffline(
        [FromBody] List<CapturePhotoRequestDto> items,
        CancellationToken ct = default)
    {
        var result = await _captureService.SyncOfflineCapturesAsync(CurrentPlayerId, items, ct);
        return Ok(result);
    }

    [HttpGet("history")]
    public async Task<ActionResult<List<CaptureHistoryItemDto>>> History(CancellationToken ct = default)
    {
        return Ok(await _captureService.GetCaptureHistoryAsync(CurrentPlayerId, ct));
    }
}

[ApiController]
[Route("api/expeditions")]
public sealed class ExpeditionController : ControllerBase
{
    private readonly IExpeditionService _expeditionService;

    public ExpeditionController(IExpeditionService expeditionService)
    {
        _expeditionService = expeditionService;
    }

    private Guid CurrentPlayerId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("globe")]
    public async Task<ActionResult<ExpeditionGlobeOverviewDto>> GetGlobe(CancellationToken ct = default)
    {
        return Ok(await _expeditionService.GetGlobeOverviewAsync(CurrentPlayerId, ct));
    }

    [HttpPost("start")]
    public async Task<ActionResult<ExpeditionActionResultDto>> Start(
        [FromBody] StartExpeditionRequestDto request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var res = await _expeditionService.StartExpeditionAsync(
            request with { PlayerId = CurrentPlayerId, RequestId = request.RequestId ?? idempotencyKey }, ct);
        return res.Success ? Ok(res) : BadRequest(res);
    }

    [HttpPost("{missionId:guid}/claim")]
    public async Task<ActionResult<ExpeditionActionResultDto>> Claim(
        Guid missionId,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var res = await _expeditionService.ClaimExpeditionAsync(CurrentPlayerId, missionId, idempotencyKey, ct);
        return res.Success ? Ok(res) : BadRequest(res);
    }

    [HttpPost("{missionId:guid}/cancel")]
    public async Task<ActionResult<ExpeditionActionResultDto>> Cancel(
        Guid missionId,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var res = await _expeditionService.CancelExpeditionAsync(CurrentPlayerId, missionId, idempotencyKey, ct);
        return res.Success ? Ok(res) : BadRequest(res);
    }
}

[ApiController]
[Route("api/laboratory")]
public sealed class LaboratoryController : ControllerBase
{
    private readonly ILaboratoryService _laboratoryService;

    public LaboratoryController(ILaboratoryService laboratoryService)
    {
        _laboratoryService = laboratoryService;
    }

    private Guid CurrentPlayerId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("overview")]
    public async Task<ActionResult<LaboratoryOverviewDto>> Overview(CancellationToken ct = default)
    {
        return Ok(await _laboratoryService.GetOverviewAsync(CurrentPlayerId, ct));
    }

    [HttpPost("fuse")]
    public async Task<ActionResult<LaboratoryFusionResultDto>> Fuse(
        [FromBody] LaboratoryFusionRequestDto request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var res = await _laboratoryService.FuseCardsAsync(
            request with { PlayerId = CurrentPlayerId, RequestId = request.RequestId ?? idempotencyKey }, ct);
        return Ok(res);
    }
}

[ApiController]
[Route("api/battles")]
public sealed class BattleController : ControllerBase
{
    private readonly IBattleService _battleService;

    public BattleController(IBattleService battleService)
    {
        _battleService = battleService;
    }

    private Guid CurrentPlayerId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("arena")]
    public async Task<ActionResult<BattleArenaOverviewDto>> Arena(CancellationToken ct = default)
    {
        return Ok(await _battleService.GetArenaOverviewAsync(CurrentPlayerId, ct));
    }

    [HttpPost("fight")]
    public async Task<ActionResult<BattleMatchResultDto>> Fight(
        [FromBody] StartBattleRequestDto request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var res = await _battleService.StartAndResolveMatchAsync(
            request with { PlayerId = CurrentPlayerId, RequestId = request.RequestId ?? idempotencyKey }, ct);
        return res.Success ? Ok(res) : BadRequest(res);
    }
}

[ApiController]
[Route("api/social")]
public sealed class SocialController : ControllerBase
{
    private readonly ISocialTradeService _socialService;

    public SocialController(ISocialTradeService socialService)
    {
        _socialService = socialService;
    }

    private Guid CurrentPlayerId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("overview")]
    public async Task<ActionResult<SocialOverviewDto>> Overview(CancellationToken ct = default) =>
        Ok(await _socialService.GetOverviewAsync(CurrentPlayerId, ct));

    public record TradeProposeBody(Guid FriendId, Guid OfferedCardId, Guid RequestedCardId);
    public record TradeRespondBody(bool Accept);
    public record GiftBody(Guid FriendId, Guid PlayerCardId);

    [HttpPost("trades")]
    public async Task<ActionResult<SocialActionResultDto>> ProposeTrade([FromBody] TradeProposeBody body, CancellationToken ct = default) =>
        Ok(await _socialService.ProposeTradeAsync(CurrentPlayerId, body.FriendId, body.OfferedCardId, body.RequestedCardId, ct));

    [HttpPost("trades/{tradeOfferId:guid}/respond")]
    public async Task<ActionResult<SocialActionResultDto>> RespondTrade(
        Guid tradeOfferId,
        [FromBody] TradeRespondBody body,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default) =>
        Ok(await _socialService.RespondToTradeAsync(CurrentPlayerId, tradeOfferId, body.Accept, ct, idempotencyKey));

    [HttpPost("gifts")]
    public async Task<ActionResult<SocialActionResultDto>> SendGift(
        [FromBody] GiftBody body,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default) =>
        Ok(await _socialService.SendGiftAsync(CurrentPlayerId, body.FriendId, body.PlayerCardId, ct, idempotencyKey));
}
