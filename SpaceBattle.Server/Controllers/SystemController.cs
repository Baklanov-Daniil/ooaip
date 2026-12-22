using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
namespace SpaceBattle.Server.Controllers;
[Route("")]
public sealed class SystemController(GameApiService api) : ApiControllerBase
{
    [HttpGet(Order = 0)]
    public IActionResult Arena([FromServices] IWebHostEnvironment environment) =>
        File(api.ArenaPage(environment.ContentRootPath, environment.WebRootPath), "text/html");
    [HttpGet("index.html")]
    public IActionResult ArenaByFileName([FromServices] IWebHostEnvironment environment) =>
        File(api.ArenaPage(environment.ContentRootPath, environment.WebRootPath), "text/html");
    [HttpGet("admin.html")]
    public IActionResult Admin([FromServices] IWebHostEnvironment environment) =>
        File(api.AdminPage(environment.ContentRootPath, environment.WebRootPath), "text/html");
    [HttpGet("health")]
    public IActionResult Health() => Ok(api.Health());
    [HttpGet("ready")]
    public IActionResult Ready()
    {
        var response = api.Readiness(out var ready);
        return StatusCode(ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable, response);
    }
    [HttpGet("{**path}", Order = 100)]
    public IActionResult NotFoundRoute() => NotFound(new ErrorResponse("Endpoint was not found"));
}