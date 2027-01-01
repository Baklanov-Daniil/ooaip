using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
namespace SpaceBattle.Server.Controllers;
[Route("games")]
public sealed class GamesController(GameApiService api) : ApiControllerBase
{
    [HttpGet]
    public IActionResult List() => Ok(new { games = api.GetGames() });
    [HttpGet("{gameId}")]
    public IActionResult Get(string gameId)
    {
        var snapshot = api.GetGame(gameId);
        return snapshot is null ? NotFound(new ErrorResponse("Game was not found")) : Ok(snapshot);
    }
    [HttpGet("{gameId}/events")]
    public IActionResult Events(string gameId, [FromQuery] long? after, [FromQuery] int? limit)
    {
        var events = api.GetEvents(gameId, after, limit);
        return events is null ? NotFound(new ErrorResponse("Game was not found")) : Ok(events);
    }
    [HttpPost]
    public IActionResult Create([FromBody] CreateGameRequest request) => FromOperation(api.CreateGame(request));
    [HttpPost("{gameId}/reset")]
    public async Task<IActionResult> Reset(string gameId, [FromBody] ResetArenaRequest? request, CancellationToken ct) =>
        FromOperation(await api.ResetAsync(gameId, request, ct));
    [HttpPost("{gameId}/simulation/start")]
    public async Task<IActionResult> StartSimulation(string gameId, CancellationToken ct) =>
        FromOperation(await api.SetAutoTickAsync(gameId, true, ct));
    [HttpPost("{gameId}/simulation/stop")]
    public async Task<IActionResult> StopSimulation(string gameId, CancellationToken ct) =>
        FromOperation(await api.SetAutoTickAsync(gameId, false, ct));
    [HttpPost("{gameId}/tick")]
    public async Task<IActionResult> Tick(string gameId, CancellationToken ct) =>
        FromOperation(await api.TickAsync(gameId, ct));
}