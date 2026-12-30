using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
namespace SpaceBattle.Server.Controllers;
[Route("games")]
public sealed class GamesController(GameQueryService queries, GameCommandService commands) : ApiControllerBase
{
    [HttpGet]
    public IActionResult List() => Ok(new { games = queries.GetGames() });
    [HttpGet("{gameId}")]
    public IActionResult Get(string gameId)
    {
        var snapshot = queries.GetGame(gameId);
        if (snapshot is null)
            return NotFound(new ErrorResponse("Game was not found"));
        return Ok(snapshot);
    }
    [HttpGet("{gameId}/events")]
    public IActionResult Events(string gameId, [FromQuery] long? after, [FromQuery] int? limit)
    {
        var events = queries.GetEvents(gameId, after, limit);
        if (events is null)
            return NotFound(new ErrorResponse("Game was not found"));
        return Ok(events);
    }
    [HttpPost]
    public IActionResult Create([FromBody] CreateGameRequest request) => FromOperation(commands.CreateGame(request));
    [HttpPost("{gameId}/reset")]
    public async Task<IActionResult> Reset(string gameId, [FromBody] ResetArenaRequest? request, CancellationToken ct) =>
        FromOperation(await commands.ResetAsync(gameId, request, ct));
    [HttpPost("{gameId}/simulation/start")]
    public async Task<IActionResult> StartSimulation(string gameId, CancellationToken ct) =>
        FromOperation(await commands.SetAutoTickAsync(gameId, true, ct));
    [HttpPost("{gameId}/simulation/stop")]
    public async Task<IActionResult> StopSimulation(string gameId, CancellationToken ct) =>
        FromOperation(await commands.SetAutoTickAsync(gameId, false, ct));
    [HttpPost("{gameId}/tick")]
    public async Task<IActionResult> Tick(string gameId, CancellationToken ct) =>
        FromOperation(await commands.TickAsync(gameId, ct));
}
