using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

namespace Plantry.Web.Api;

internal static class ApiProblem
{
    public static ProblemHttpResult Create(
        int statusCode,
        string title,
        string detail,
        string errorCode) =>
        TypedResults.Problem(
            title: title,
            detail: detail,
            statusCode: statusCode,
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });

    public static ValidationProblem Validation(
        IDictionary<string, string[]> errors,
        string errorCode = "validation_failed") =>
        TypedResults.ValidationProblem(
            errors,
            title: "One or more validation errors occurred.",
            extensions: new Dictionary<string, object?> { ["errorCode"] = errorCode });
}
