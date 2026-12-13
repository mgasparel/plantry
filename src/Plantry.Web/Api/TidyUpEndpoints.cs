using Microsoft.AspNetCore.Mvc;
using Plantry.Composition.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Housekeeping;
using Plantry.Web.Pages.TidyUp;

namespace Plantry.Web.Api;

internal static class TidyUpEndpoints
{
    public static RouteGroupBuilder MapTidyUpEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/tidy-up")
            .WithTags("TidyUp")
            .RequireAuthorization();

        group.MapGet("/", GetTidyUpAsync)
            .WithName("GetTidyUp")
            .Produces<TidyUpPageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/dismiss", DismissFindingAsync)
            .WithName("PostTidyUpDismiss")
            .Produces<TidyUpPageResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapPost("/restore", RestoreFindingAsync)
            .WithName("PostTidyUpRestore")
            .Produces<TidyUpPageResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return group;
    }

    private static async Task<IResult> GetTidyUpAsync(
        GetTidyUpPageQuery getTidyUpPage,
        IClock clock,
        CancellationToken ct)
    {
        var result = await getTidyUpPage.ExecuteAsync(ct);
        return TypedResults.Ok(ToResponse(result, clock.UtcNow));
    }

    private static async Task<IResult> DismissFindingAsync(
        [FromBody] DismissTidyUpFindingRequest request,
        DismissFindingCommand dismissFinding,
        GetTidyUpPageQuery getTidyUpPage,
        ITenantContext tenant,
        IClock clock,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.DetectorId))
            errors["detectorId"] = ["Detector ID is required."];
        if (request.SubjectId == Guid.Empty)
            errors["subjectId"] = ["Subject ID is required."];
        if (string.IsNullOrWhiteSpace(request.FactsFingerprint))
            errors["factsFingerprint"] = ["Facts fingerprint is required."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        if (tenant.HouseholdId is not { } householdId)
        {
            return ApiProblem.Create(
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "No household context available.",
                "unauthorized");
        }

        await dismissFinding.ExecuteAsync(
            HouseholdId.From(householdId),
            new DetectorId(request.DetectorId.Trim()),
            request.SubjectId,
            request.FactsFingerprint,
            ct);

        var refreshed = await getTidyUpPage.ExecuteAsync(ct);
        return TypedResults.Ok(ToResponse(refreshed, clock.UtcNow));
    }

    private static async Task<IResult> RestoreFindingAsync(
        [FromBody] RestoreTidyUpFindingRequest request,
        RestoreFindingCommand restoreFinding,
        GetTidyUpPageQuery getTidyUpPage,
        ITenantContext tenant,
        IClock clock,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.DetectorId))
            errors["detectorId"] = ["Detector ID is required."];
        if (request.SubjectId == Guid.Empty)
            errors["subjectId"] = ["Subject ID is required."];
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        if (tenant.HouseholdId is not { } householdId)
        {
            return ApiProblem.Create(
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                "No household context available.",
                "unauthorized");
        }

        await restoreFinding.ExecuteAsync(
            HouseholdId.From(householdId),
            new DetectorId(request.DetectorId.Trim()),
            request.SubjectId,
            ct);

        var refreshed = await getTidyUpPage.ExecuteAsync(ct);
        return TypedResults.Ok(ToResponse(refreshed, clock.UtcNow));
    }

    private static TidyUpPageResponse ToResponse(TidyUpPageResult result, DateTimeOffset nowUtc) =>
        new(
            result.OpenCount,
            result.IsAllTidy,
            result.Groups.Select(g => new TidyUpGroupDto(
                g.DetectorId.Value,
                g.Title,
                g.Consequence,
                g.IconName,
                g.Severity.ToString(),
                g.Rows.Select(r => ToFindingDto(r.Finding)).ToList())).ToList(),
            result.Dismissed.Select(d => new DismissedTidyUpFindingDto(
                ToFindingDto(d.Finding),
                d.DismissedAtUtc,
                TidyUpDisplay.DismissedAgo(d.DismissedAtUtc, nowUtc))).ToList());

    private static TidyUpFindingDto ToFindingDto(Finding f) =>
        new(
            f.DetectorId.Value,
            f.SubjectId,
            f.SubjectName,
            f.Specifics,
            f.Consequence,
            f.FixUrl,
            f.FixLabel,
            f.FactsFingerprint);
}

public sealed record TidyUpPageResponse(
    int OpenCount,
    bool IsAllTidy,
    IReadOnlyList<TidyUpGroupDto> Groups,
    IReadOnlyList<DismissedTidyUpFindingDto> Dismissed);

public sealed record TidyUpGroupDto(
    string DetectorId,
    string Title,
    string Consequence,
    string IconName,
    string Severity,
    IReadOnlyList<TidyUpFindingDto> Rows);

public sealed record TidyUpFindingDto(
    string DetectorId,
    Guid SubjectId,
    string SubjectName,
    string Specifics,
    string Consequence,
    string FixUrl,
    string FixLabel,
    string FactsFingerprint);

public sealed record DismissedTidyUpFindingDto(
    TidyUpFindingDto Finding,
    DateTimeOffset DismissedAtUtc,
    string DismissedAgo);

public sealed record DismissTidyUpFindingRequest(
    string DetectorId,
    Guid SubjectId,
    string FactsFingerprint);

public sealed record RestoreTidyUpFindingRequest(
    string DetectorId,
    Guid SubjectId);
