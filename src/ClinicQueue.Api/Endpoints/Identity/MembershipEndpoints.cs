using System.Security.Claims;
using ClinicQueue.Application.Identity;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Authorization;
using ClinicQueue.Infrastructure.Tenancy;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ClinicQueue.Api.Endpoints.Identity;

public static class MembershipEndpoints
{
    public static RouteGroupBuilder MapMembershipEndpoints(this RouteGroupBuilder group)
    {
        group.MapPost("/clinics/{clinicId:guid}/memberships/receptionists",
                (Guid clinicId, InviteReceptionistRequest request, HttpContext http, IValidator<InviteReceptionistRequest> v, IInviteReceptionistHandler h, CancellationToken ct) =>
                    InviteAsync(ClinicRole.Receptionist, clinicId, request, http, v, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("InviteReceptionist");

        group.MapGet("/clinics/{clinicId:guid}/memberships/receptionists",
                (Guid clinicId, HttpContext http, IListReceptionistsHandler h, CancellationToken ct) =>
                    ListAsync(ClinicRole.Receptionist, clinicId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("ListReceptionists");

        group.MapDelete("/clinics/{clinicId:guid}/memberships/receptionists/{membershipId:guid}",
                (Guid clinicId, Guid membershipId, HttpContext http, IRevokeReceptionistHandler h, CancellationToken ct) =>
                    RevokeAsync(ClinicRole.Receptionist, clinicId, membershipId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("RevokeReceptionist");

        // Doctor provisioning (onboarding wizard): same handlers, Doctor role.
        group.MapPost("/clinics/{clinicId:guid}/memberships/doctors",
                (Guid clinicId, InviteReceptionistRequest request, HttpContext http, IValidator<InviteReceptionistRequest> v, IInviteReceptionistHandler h, CancellationToken ct) =>
                    InviteAsync(ClinicRole.Doctor, clinicId, request, http, v, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("InviteDoctor");

        group.MapGet("/clinics/{clinicId:guid}/memberships/doctors",
                (Guid clinicId, HttpContext http, IListReceptionistsHandler h, CancellationToken ct) =>
                    ListAsync(ClinicRole.Doctor, clinicId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("ListDoctors");

        group.MapDelete("/clinics/{clinicId:guid}/memberships/doctors/{membershipId:guid}",
                (Guid clinicId, Guid membershipId, HttpContext http, IRevokeReceptionistHandler h, CancellationToken ct) =>
                    RevokeAsync(ClinicRole.Doctor, clinicId, membershipId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("RevokeDoctor");

        group.MapPost("/clinics/{clinicId:guid}/memberships/receptionists/{membershipId:guid}/setup-code",
                (Guid clinicId, Guid membershipId, HttpContext http, IRegenerateStaffSetupCodeHandler h, CancellationToken ct) =>
                    RegenerateSetupCodeAsync(ClinicRole.Receptionist, clinicId, membershipId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("RegenerateReceptionistSetupCode");

        group.MapPost("/clinics/{clinicId:guid}/memberships/doctors/{membershipId:guid}/setup-code",
                (Guid clinicId, Guid membershipId, HttpContext http, IRegenerateStaffSetupCodeHandler h, CancellationToken ct) =>
                    RegenerateSetupCodeAsync(ClinicRole.Doctor, clinicId, membershipId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("RegenerateDoctorSetupCode");

        return group;
    }

    private static async Task<IResult> RegenerateSetupCodeAsync(
        ClinicRole role,
        Guid clinicId,
        Guid membershipId,
        HttpContext httpContext,
        IRegenerateStaffSetupCodeHandler handler,
        CancellationToken cancellationToken)
    {
        var access = EnsureOwnerAccess(httpContext, clinicId);
        if (access.Error is not null)
        {
            return access.Error;
        }

        try
        {
            var result = await handler.HandleAsync(
                new RegenerateStaffSetupCodeCommand(clinicId, access.UserId!.Value, membershipId, role),
                cancellationToken);
            return Results.Ok(new
            {
                setupToken = result.SetupToken,
                setupLink = result.SetupLink,
                setupExpiresAt = result.ExpiresAt
            });
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return Results.NotFound();
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static async Task<IResult> InviteAsync(
        ClinicRole role,
        Guid clinicId,
        InviteReceptionistRequest request,
        HttpContext httpContext,
        IValidator<InviteReceptionistRequest> validator,
        IInviteReceptionistHandler handler,
        CancellationToken cancellationToken)
    {
        var access = EnsureOwnerAccess(httpContext, clinicId);
        if (access.Error is not null)
        {
            return access.Error;
        }

        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        try
        {
            var result = await handler.HandleAsync(
                new InviteReceptionistCommand(clinicId, access.UserId!.Value, request.Email, request.Name, role),
                cancellationToken);

            return Results.Created(
                $"/api/v1/clinics/{clinicId}/memberships/{result.MembershipId}",
                new
                {
                    membershipId = result.MembershipId,
                    userId = result.UserId,
                    name = result.Name,
                    setupRequired = result.SetupRequired,
                    setupToken = result.SetupToken,
                    setupLink = result.SetupLink,
                    setupExpiresAt = result.SetupExpiresAt,
                    setupPendingElsewhere = result.SetupPendingElsewhere
                });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> ListAsync(
        ClinicRole role,
        Guid clinicId,
        HttpContext httpContext,
        IListReceptionistsHandler handler,
        CancellationToken cancellationToken)
    {
        var access = EnsureOwnerAccess(httpContext, clinicId);
        if (access.Error is not null)
        {
            return access.Error;
        }

        var rows = await handler.HandleAsync(clinicId, cancellationToken, role);
        return Results.Ok(rows.Select(r => new
        {
            membershipId = r.MembershipId,
            userId = r.UserId,
            emailOrPhone = r.EmailOrPhone,
            status = r.Status,
            createdAt = r.CreatedAt,
            setupPending = r.SetupPending
        }));
    }

    private static async Task<IResult> RevokeAsync(
        ClinicRole role,
        Guid clinicId,
        Guid membershipId,
        HttpContext httpContext,
        IRevokeReceptionistHandler handler,
        CancellationToken cancellationToken)
    {
        var access = EnsureOwnerAccess(httpContext, clinicId);
        if (access.Error is not null)
        {
            return access.Error;
        }

        try
        {
            await handler.HandleAsync(
                new RevokeReceptionistCommand(clinicId, access.UserId!.Value, membershipId, role),
                cancellationToken);
            return Results.NoContent();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return Results.NotFound();
        }
    }

    private static (Guid? UserId, IResult? Error) EnsureOwnerAccess(HttpContext httpContext, Guid clinicId)
    {
        var userIdRaw = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdRaw, out var userId))
        {
            return (null, Results.Unauthorized());
        }

        if (httpContext.User.IsInRole(Roles.SuperAdmin))
        {
            return (userId, null);
        }

        var claim = httpContext.User.FindFirstValue(JwtTenantProvider.ClinicIdClaimType);
        if (!Guid.TryParse(claim, out var jwtClinicId) || jwtClinicId != clinicId)
        {
            return (null, Results.Forbid());
        }

        return (userId, null);
    }
}
