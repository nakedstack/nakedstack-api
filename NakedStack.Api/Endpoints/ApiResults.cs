using NakedStack.Contracts.Legacy;

namespace NakedStack.Api.Endpoints;

/// <summary>Risposte di errore uniformi.</summary>
public static class ApiResults
{
    public static IResult Error(string message, int statusCode = 500)
        => Results.Json(new ErrorResponse { Error = message }, statusCode: statusCode);

    public static IResult BadRequest(string message) => Error(message, 400);
    public static IResult NotFound(string message) => Error(message, 404);
    public static IResult Gone(string message) => Error(message, 410);
}
