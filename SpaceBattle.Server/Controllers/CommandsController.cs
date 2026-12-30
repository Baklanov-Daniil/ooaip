using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
namespace SpaceBattle.Server.Controllers;
[Route("commands")]
public sealed class CommandsController(GameQueryService queries) : ApiControllerBase
{
    [HttpGet("{commandId}")]
    public IActionResult Get(string commandId)
    {
        var result = queries.GetCommandStatus(commandId);
        if (result is null)
            return NotFound(new ErrorResponse("Command was not found"));
        return Ok(result);
    }
}
