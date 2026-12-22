using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
using SpaceBattle.Server.Queues;
namespace SpaceBattle.Server.Controllers;
[Route("admin")]
public sealed class AdminController(GameApiService api, ICommandQueueState queueState) : ApiControllerBase
{
    [HttpPost("games/create-default")]
    public IActionResult CreateDefaultGame() => FromOperation(api.CreateDefaultGame());
    [HttpGet("games/state")]
    public IActionResult GameState() => Ok(api.GetGameAdminState());
    [HttpGet("state")]
    public IActionResult State() => Ok(api.GetAdminState());
    [HttpPost("games/{gameId}/force-end")]
    public IActionResult ForceEnd(string gameId) => FromOperation(api.ForceEndGame(gameId));
    [HttpPost("workers/{partition:int}/stop")]
    public async Task<IActionResult> StopWorker(int partition, CancellationToken ct)
    {
        if (!queueState.IsAccepting)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse("Server is shutting down"));
        var (error, request) = await AdminProtocol.ReadStopRequestAsync(Request, ct);
        return error is not null
            ? BadRequest(new ErrorResponse(error))
            : FromOperation(await api.StopWorkerAsync(partition, request, ct));
    }
    [HttpPost("workers/{partition:int}/start")]
    public IActionResult StartWorker(int partition) => FromOperation(api.StartWorker(partition));
    [HttpPost("dump")]
    public async Task<IActionResult> Dump(CancellationToken ct) => FromOperation(await api.DumpAsync(ct));
    [HttpGet("games/{gameId}/log")]
    public IActionResult GameLog(string gameId) => FromOperation(api.GameLog(gameId));
    [HttpGet("log")]
    public IActionResult ServerLog() => FromOperation(api.ServerLog());
    [HttpPost("shutdown")]
    public async Task<IActionResult> Shutdown(CancellationToken ct) => FromOperation(await api.ShutdownAsync(ct));
    [HttpPost("restore")]
    public async Task<IActionResult> Restore(CancellationToken ct) =>
        // Лимит тела для restore ставится в пайплайне (до начала чтения тела), а не здесь:
        // после прочтения буфера модернизировать MaxRequestBodySize уже нельзя.
        FromOperation(await api.RestoreAsync(Request.Body, Request.ContentLength, ct));
    [HttpPost("games/{gameId}/migrate")]
    public async Task<IActionResult> Migrate(string gameId, [FromBody] MigrateGameRequest request, CancellationToken ct) =>
        FromOperation(await api.MigrateAsync(gameId, request, ct));
}