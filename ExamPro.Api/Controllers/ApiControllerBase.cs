using Microsoft.AspNetCore.Mvc;

namespace ExamPro.Api.Controllers;

/// <summary>Shared helpers: every error is returned as ProblemDetails with a readable title.</summary>
[ApiController]
public abstract class ApiControllerBase : ControllerBase
{
    protected ObjectResult Fail(int statusCode, string message) =>
        Problem(title: message, statusCode: statusCode);

    protected static string Clean(string? value) => value?.Trim() ?? "";
}
