using Bioma.Application.DTOs;
using Bioma.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace Bioma.Api.Controllers;

/// <summary>
/// Contrôleur REST de l'Épique 10 : Batailles 1v1 (US-55 à US-60).
/// </summary>
[ApiController]
[Route("api/battles")]
public class BattleController : ControllerBase
{
    private readonly IBattleService _battleService;

    public BattleController(IBattleService battleService)
    {
        _battleService = battleService;
    }

    [HttpGet("{playerId:guid}/overview")]
    public async Task<ActionResult<BattleOverviewDto>> GetOverview(Guid playerId, CancellationToken ct = default)
    {
        var overview = await _battleService.GetOverviewAsync(playerId, ct);
        return Ok(overview);
    }

    [HttpPost("{playerId:guid}/heartbeat")]
    public async Task<IActionResult> Heartbeat(Guid playerId, CancellationToken ct = default)
    {
        await _battleService.HeartbeatOnlineAsync(playerId, ct);
        return NoContent();
    }

    [HttpGet("{playerId:guid}/opponents")]
    public async Task<ActionResult<List<BattleOpponentDto>>> SearchOpponents(
        Guid playerId,
        [FromQuery] string? query = null,
        [FromQuery] int limit = 10,
        CancellationToken ct = default)
    {
        var opponents = await _battleService.SearchOpponentsAsync(playerId, query, limit, ct);
        return Ok(opponents);
    }

    [HttpPost("{playerId:guid}/start")]
    public async Task<ActionResult<BattleResultDto>> StartBattle(
        Guid playerId,
        [FromBody] StartBattleRequestDto? request,
        [FromHeader(Name = "Idempotency-Key")] Guid? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var baseReq = request ?? new StartBattleRequestDto(playerId);
        var payload = baseReq with
        {
            PlayerId = playerId,
            RequestId = baseReq.RequestId ?? idempotencyKey
        };
        var result = await _battleService.StartBattleAsync(payload, ct);
        return result.Success ? Ok(result) : BadRequest(result);
    }

    [HttpGet("{playerId:guid}/history")]
    public async Task<ActionResult<List<BattleHistoryItemDto>>> GetHistory(
        Guid playerId,
        [FromQuery] int limit = 20,
        CancellationToken ct = default)
    {
        var history = await _battleService.GetMatchHistoryAsync(playerId, limit, ct);
        return Ok(history);
    }

    [HttpGet("leaderboard")]
    public async Task<ActionResult<List<BattleLeaderboardEntryDto>>> GetLeaderboard(
        [FromQuery] int limit = 20,
        CancellationToken ct = default)
    {
        Guid? playerId = Guid.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var id)
            ? id
            : null;
        var leaderboard = await _battleService.GetLeaderboardAsync(playerId, limit, ct);
        return Ok(leaderboard);
    }
}
