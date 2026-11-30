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
                (Guid clinicId, CreateStaffInvitationRequest request, HttpContext http, IValidator<CreateStaffInvitationRequest> v, ICreateStaffInvitationHandler h, CancellationToken ct) =>
                    InviteAsync(ClinicRole.Receptionist, clinicId, request, http, v, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("InviteReceptionist")
            .WithSummary("Create a redeemable receptionist invitation code");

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
                (Guid clinicId, CreateStaffInvitationRequest request, HttpContext http, IValidator<CreateStaffInvitationRequest> v, ICreateStaffInvitationHandler h, CancellationToken ct) =>
                    InviteAsync(ClinicRole.Doctor, clinicId, request, http, v, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("InviteDoctor")
            .WithSummary("Create a redeemable doctor invitation code");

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

        group.MapGet("/clinics/{clinicId:guid}/staff-invitations",
                (Guid clinicId, HttpContext http, IListStaffInvitationsHandler h, CancellationToken ct) =>
                    ListInvitationsAsync(clinicId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("ListStaffInvitations");

        group.MapDelete("/clinics/{clinicId:guid}/staff-invitations/{invitationId:guid}",
                (Guid clinicId, Guid invitationId, HttpContext http, IRevokeStaffInvitationHandler h, CancellationToken ct) =>
                    RevokeInvitationAsync(clinicId, invitationId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("RevokeStaffInvitation");

        group.MapPost("/clinics/{clinicId:guid}/staff-invitations/{invitationId:guid}/reissue",
                (Guid clinicId, Guid invitationId, HttpContext http, IReissueStaffInvitationHandler h, CancellationToken ct) =>
                    ReissueInvitationAsync(clinicId, invitationId, http, h, ct))
            .RequireAuthorization(Policies.ClinicOwner)
            .WithName("ReissueStaffInvitation");

        // Redeem as the signed-in user: any authenticated identity (staff elsewhere, a patient who also works here).
        group.MapPost("/staff-invitations/redeem", RedeemAsync)
            .RequireAuthorization()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Sensitive)
            .WithName("RedeemStaffInvitation")
            .WithSummary("Attach the invitation's staff membership to the signed-in user");

        group.MapGet("/staff-invitations/preview", PreviewAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Login)
            .WithName("PreviewStaffInvitation")
            .WithSummary("Clinic name and role for a valid invitation code (generic 404 otherwise)");

        return group;
    }

    private static async Task<IResult> InviteAsync(
        ClinicRole role,
        Guid clinicId,
        CreateStaffInvitationRequest request,
        HttpContext httpContext,
        IValidator<CreateStaffInvitationRequest> validator,
        ICreateStaffInvitationHandler handler,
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

        var issued = await handler.HandleAsync(
            new CreateStaffInvitationCommand(clinicId, access.UserId!.Value, role, request.Name),
            cancellationToken);
        return Results.Created($"/api/v1/clinics/{clinicId}/staff-invitations/{issued.InvitationId}", IssuedBody(issued));
    }

    private static object IssuedBody(StaffInvitationIssued issued) => new
    {
        invitationId = issued.InvitationId,
        role = issued.Role,
        displayName = issued.DisplayName,
        code = issued.Code,
        link = issued.Link,
        expiresAt = issued.ExpiresAt
    };

    private static async Task<IResult> ListInvitationsAsync(
        Guid clinicId,
        HttpContext httpContext,
        IListStaffInvitationsHandler handler,
        CancellationToken cancellationToken)
    {
        var access = EnsureOwnerAccess(httpContext, clinicId);
        if (access.Error is not null)
        {
            return access.Error;
        }

        var rows = await handler.HandleAsync(clinicId, cancellationToken);
        return Results.Ok(rows.Select(r => new
        {
            invitationId = r.InvitationId,
            role = r.Role,
            displayName = r.DisplayName,
            createdAt = r.CreatedAt,
            expiresAt = r.ExpiresAt,
            expired = r.Expired
        }));
    }

    private static async Task<IResult> RevokeInvitationAsync(
        Guid clinicId,
        Guid invitationId,
        HttpContext httpContext,
        IRevokeStaffInvitationHandler handler,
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
                new RevokeStaffInvitationCommand(clinicId, access.UserId!.Value, invitationId), cancellationToken);
            return Results.NoContent();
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

    private static async Task<IResult> ReissueInvitationAsync(
        Guid clinicId,
        Guid invitationId,
        HttpContext httpContext,
        IReissueStaffInvitationHandler handler,
        CancellationToken cancellationToken)
    {
        var access = EnsureOwnerAccess(httpContext, clinicId);
        if (access.Error is not null)
        {
            return access.Error;
        }

        try
        {
            var issued = await handler.HandleAsync(
                new RevokeStaffInvitationCommand(clinicId, access.UserId!.Value, invitationId), cancellationToken);
            return Results.Ok(IssuedBody(issued));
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

    private static async Task<IResult> RedeemAsync(
        RedeemStaffInvitationRequest request,
        HttpContext httpContext,
        IValidator<RedeemStaffInvitationRequest> validator,
        IRedeemStaffInvitationHandler handler,
        CancellationToken cancellationToken)
    {
        var userIdRaw = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdRaw, out var userId))
        {
            return Results.Unauthorized();
        }

        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        try
        {
            var redeemed = await handler.HandleAsync(new RedeemStaffInvitationCommand(request.Code, userId), cancellationToken);
            return Results.Ok(new { clinicId = redeemed.ClinicId, role = redeemed.Role });
        }
        catch (InvalidStaffInvitationException ex)
        {
            return Results.Problem(title: ex.Message, detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (AlreadyStaffMemberException ex)
        {
            return Results.Problem(title: ex.Message, detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static async Task<IResult> PreviewAsync(
        string? code,
        IPreviewStaffInvitationHandler handler,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 200)
        {
            return Results.NotFound();
        }

        var preview = await handler.HandleAsync(code, cancellationToken);
        return preview is null
            ? Results.NotFound()
            : Results.Ok(new { clinicName = preview.ClinicName, role = preview.Role });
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
            createdAt = r.CreatedAt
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
