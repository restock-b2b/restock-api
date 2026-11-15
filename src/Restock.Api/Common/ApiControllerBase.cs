using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Restock.Application.Common;

namespace Restock.Api.Common;

/// <summary>
/// Base for every controller: turns an Application <see cref="Error"/> into an RFC 7807
/// ProblemDetails response, so all endpoints report failures the same way.
/// </summary>
[ApiController]
// No [Produces("application/json")] here: it would force error bodies to application/json too,
// and RFC 7807 requires application/problem+json. AuthEndpointTests checks this.
public abstract class ApiControllerBase : ControllerBase
{
    private const string ErrorTypeBase = "https://restock.ge/errors/";

    /// <summary>200 with the value, or the error as ProblemDetails.</summary>
    protected ActionResult OkOrProblem<T>(Result<T> result) => result.IsSuccess ? Ok(result.Value) : Problem(result.Error);

    /// <summary>204, or the error as ProblemDetails.</summary>
    protected ActionResult NoContentOrProblem(Result result) => result.IsSuccess ? NoContent() : Problem(result.Error);

    protected ActionResult Problem(Error error)
    {
        if (error is ValidationError validation)
        {
            var errors = validation.Errors.ToDictionary(
                e => JsonNamingPolicy.CamelCase.ConvertName(e.Key),   // match the JSON field names
                e => e.Value);
            var details = new ValidationProblemDetails(errors)
            {
                Type = ErrorTypeBase + validation.Code,
                Title = validation.Message,
                Status = StatusCodes.Status400BadRequest,
            };
            details.Extensions["code"] = validation.Code;
            details.Extensions["traceId"] = Activity.Current?.Id ?? HttpContext.TraceIdentifier;
            return ValidationProblem(details);
        }

        var status = error.Type switch
        {
            ErrorType.Validation => StatusCodes.Status400BadRequest,
            ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
            ErrorType.Forbidden => StatusCodes.Status403Forbidden,
            ErrorType.NotFound => StatusCodes.Status404NotFound,
            ErrorType.Conflict => StatusCodes.Status409Conflict,
            ErrorType.Locked => StatusCodes.Status423Locked,
            ErrorType.ExternalService => StatusCodes.Status502BadGateway,
            _ => StatusCodes.Status500InternalServerError,
        };

        // ProblemDetailsFactory adds traceId and honours AddProblemDetails customisations.
        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, statusCode: status, title: error.Message, type: ErrorTypeBase + error.Code);
        problem.Extensions["code"] = error.Code;   // stable, machine-readable; clients switch on this
        return new ObjectResult(problem) { StatusCode = status };
    }
}
