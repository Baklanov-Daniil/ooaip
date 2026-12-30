using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
using SpaceBattle.Server.Queues;
namespace SpaceBattle.Server.Controllers;
[Route("admin")]
public sealed class AdminController(
    WorkerAdminService workers,
    GameCommandService commands,
    GameQueryService queries,
    ServerLifecycleService lifecycle,
    ICommandQueueState queueState) : ApiControllerBase
{
    [HttpPost("games/create-default")]
    public IActionResult CreateDefaultGame() => FromOperation(commands.CreateDefaultGame());
    [HttpGet("games/state")]
    public IActionResult GameState() => Ok(workers.GetGameAdminState());
    [HttpGet("state")]
    public IActionResult State() => Ok(workers.GetAdminState());
    [HttpPost("games/{gameId}/force-end")]
    public IActionResult ForceEnd(string gameId) => FromOperation(commands.ForceEndGame(gameId));
    [HttpPost("workers/{partition:int}/stop")]
    public async Task<IActionResult> StopWorker(int partition, CancellationToken ct)
    {
        if (!queueState.IsAccepting)
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse("Server is shutting down"));
        var (error, request) = await AdminProtocol.ReadStopRequestAsync(Request, ct);
        if (error is not null)
            return BadRequest(new ErrorResponse(error));
        return FromOperation(await workers.StopWorkerAsync(partition, request, ct));
    }
    [HttpPost("workers/{partition:int}/start")]
    public IActionResult StartWorker(int partition) => FromOperation(workers.StartWorker(partition));
    [HttpPost("dump")]
    public async Task<IActionResult> Dump(CancellationToken ct) => FromOperation(await lifecycle.DumpAsync(ct));
    [HttpGet("games/{gameId}/log")]
    public IActionResult GameLog(string gameId) => FromOperation(queries.GameLog(gameId));
    [HttpGet("log")]
    public IActionResult ServerLog() => FromOperation(lifecycle.ServerLog());
    [HttpPost("shutdown")]
    public async Task<IActionResult> Shutdown(CancellationToken ct) => FromOperation(await lifecycle.ShutdownAsync(ct));
    [HttpPost("restore")]
    public async Task<IActionResult> Restore(CancellationToken ct)
    {
        HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize = AdminProtocol.RestoreMaxBodyBytes;
        return FromOperation(await lifecycle.RestoreAsync(Request.Body, Request.ContentLength, ct));
    }
    [HttpPost("games/{gameId}/migrate")]
    public async Task<IActionResult> Migrate(string gameId, [FromBody] MigrateGameRequest request, CancellationToken ct) =>
        FromOperation(await commands.MigrateAsync(gameId, request, ct));
}
