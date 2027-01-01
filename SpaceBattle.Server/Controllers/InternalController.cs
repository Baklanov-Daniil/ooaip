using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Games;

namespace SpaceBattle.Server.Controllers;

[Route("internal")]
public sealed class InternalController(GamePersistence persistence, IGameRegistry registry) : ApiControllerBase
{
    [HttpPost("games")]
    public IActionResult Import([FromBody] GameDumpRecord record)
    {
        var outcome = persistence.Restore([record]);
        if (outcome.Status == RestoreStatus.Rejected)
            return BadRequest(new ErrorResponse("Game record was rejected"));
        return Ok(new { status = outcome.Status.ToString().ToLowerInvariant(), outcome.Counts });
    }

    [HttpGet("games/{gameId}")]
    public IActionResult Export(string gameId)
    {
        var record = persistence.ExportGame(gameId);
        return record is null ? NotFound(new ErrorResponse("Game was not found")) : Ok(record);
    }

    [HttpDelete("games/{gameId}")]
    public IActionResult Remove(string gameId) =>
        registry.Remove(gameId) ? NoContent() : NotFound(new ErrorResponse("Game was not found"));
}
