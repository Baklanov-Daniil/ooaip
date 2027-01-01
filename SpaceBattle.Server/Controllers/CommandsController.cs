using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
namespace SpaceBattle.Server.Controllers;
[Route("commands")]
public sealed class CommandsController(GameApiService api) : ApiControllerBase
{
    [HttpGet("{commandId}")]
    public IActionResult Get(string commandId)
    {
        var result = api.GetCommandStatus(commandId);
        return result is null ? NotFound(new ErrorResponse("Command was not found")) : Ok(result);
    }
}