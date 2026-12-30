using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
namespace SpaceBattle.Server.Controllers;
[Route("")]
public sealed class SystemController(ServerLifecycleService lifecycle) : ApiControllerBase
{
    [HttpGet(Order = 0)]
    public IActionResult Arena([FromServices] IWebHostEnvironment environment) =>
        File(lifecycle.ArenaPage(environment.ContentRootPath, environment.WebRootPath), "text/html");
    [HttpGet("admin.html")]
    public IActionResult Admin([FromServices] IWebHostEnvironment environment) =>
        File(lifecycle.AdminPage(environment.ContentRootPath, environment.WebRootPath), "text/html");
    [HttpGet("health")]
    public IActionResult Health() => Ok(lifecycle.Health());
    [HttpGet("ready")]
    public IActionResult Ready()
    {
        var response = lifecycle.Readiness(out var ready);
        if (ready)
            return Ok(response);
        return StatusCode(StatusCodes.Status503ServiceUnavailable, response);
    }
    [HttpGet("{**path}", Order = 100)]
    public IActionResult NotFoundRoute() => NotFound(new ErrorResponse("Endpoint was not found"));
}
