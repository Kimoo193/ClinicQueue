using System.Security.Claims;
using ClinicQueue.Application.Identity.Patients;
using ClinicQueue.Infrastructure.Authorization;
using ClinicQueue.Infrastructure.Tenancy;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ClinicQueue.Api.Endpoints.Identity;

public static class OfflinePatientEndpoints
{
    public static RouteGroupBuilder MapOfflinePatientEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/patients", CreateOfflinePatientAsync)
            .RequireAuthorization(Policies.Receptionist)
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Sensitive)
            .WithName("CreateOfflinePatient")
            .WithSummary("Create a reception-created patient (name + phone, no credentials)");

        group.MapGet("/patients/search", SearchPatientsAsync)
            .RequireAuthorization(Policies.Receptionist)
            .WithName("SearchPatients")
            .WithSummary("Search clinic patients by name or phone");

        group.MapPost("/patients/{membershipId:guid}/activate-access", ActivateAccessAsync)
            .RequireAuthorization(Policies.Receptionist)
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Sensitive)
            .WithName("ActivatePatientAccess")
            .WithSummary("Mint an in-clinic claim code for an offline patient");

        return group;
    }

    public sealed record CreateOfflinePatientRequest(string Name, string Phone);

    public sealed class CreateOfflinePatientRequestValidator : AbstractValidator<CreateOfflinePatientRequest>
    {
        public CreateOfflinePatientRequestValidator()
        {
            RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
            RuleFor(x => x.Phone).NotEmpty().MaximumLength(320);
        }
    }

    private static async Task<IResult> CreateOfflinePatientAsync(
        CreateOfflinePatientRequest request,
        IValidator<CreateOfflinePatientRequest> validator,
        ICreateOfflinePatientHandler handler,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        var clinicId = ResolveClinicId(httpContext);
        var userId = ResolveUserId(httpContext);
        if (clinicId is null || userId is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            var result = await handler.HandleAsync(
                new CreateOfflinePatientCommand(clinicId.Value, userId.Value, request.Name, request.Phone),
                cancellationToken);
            return Results.Created($"/api/v1/patients/{result.MembershipId}", result);
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Conflict(new { title = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> SearchPatientsAsync(
        string? q,
        ISearchPatientsHandler handler,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var clinicId = ResolveClinicId(httpContext);
        if (clinicId is null)
        {
            return Results.Unauthorized();
        }

        var results = await handler.HandleAsync(
            new SearchPatientsQuery(clinicId.Value, q ?? string.Empty),
            cancellationToken);
        return Results.Ok(results);
    }

    private static async Task<IResult> ActivateAccessAsync(
        Guid membershipId,
        IActivatePatientAccessHandler handler,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var clinicId = ResolveClinicId(httpContext);
        var userId = ResolveUserId(httpContext);
        if (clinicId is null || userId is null)
        {
            return Results.Unauthorized();
        }

        try
        {
            var result = await handler.HandleAsync(
                new ActivatePatientAccessCommand(clinicId.Value, userId.Value, membershipId),
                cancellationToken);
            return Results.Ok(result);
        }
        catch (InvalidOperationException ex) when (ex.Message == ActivatePatientAccessHandler.SharedIdentityMessage)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static Guid? ResolveClinicId(HttpContext httpContext)
    {
        var claim = httpContext.User.FindFirstValue(JwtTenantProvider.ClinicIdClaimType);
        return Guid.TryParse(claim, out var id) ? id : null;
    }

    private static Guid? ResolveUserId(HttpContext httpContext)
    {
        var raw = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }
}
