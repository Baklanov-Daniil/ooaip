using Microsoft.AspNetCore.Mvc;
using SpaceBattle.Server.Contracts;
using SpaceBattle.Server.Hosting;
namespace SpaceBattle.Server.Controllers;
[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    protected IActionResult FromOperation<T>(ApiOperationResult<T> result)
    {
        foreach (var header in result.Headers ?? new Dictionary<string, string>())
            Response.Headers[header.Key] = header.Value;
        if (result.RetryAfterSeconds is int retryAfter)
            Response.Headers.RetryAfter = retryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (result.Error is not null)
            return StatusCode(result.StatusCode, result.Details ?? new ErrorResponse(result.Error));
        if (result.StatusCode == StatusCodes.Status201Created)
            return Created(result.Location ?? string.Empty, result.Value);
        if (result.StatusCode == StatusCodes.Status202Accepted)
            return Accepted(result.Location, result.Value);
        if (result.Value is byte[] bytes)
            return File(bytes, result.Headers?.GetValueOrDefault("Content-Type") ?? "application/json");
        return StatusCode(result.StatusCode, result.Value);
    }
}