using System.Security.Claims;
using ClinicQueue.Application.Identity;
using ClinicQueue.Application.Identity.Auth;
using ClinicQueue.Domain.Identity;
using ClinicQueue.Infrastructure.Authorization;
using ClinicQueue.Application.Abstractions;
using ClinicQueue.Infrastructure.Identity;
using ClinicQueue.Infrastructure.Persistence;
using ClinicQueue.Infrastructure.Tenancy;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace ClinicQueue.Api.Endpoints.Identity;

public static class AuthEndpoints
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder group)
    {
        var auth = group.MapGroup("/auth");

        auth.MapPost("/login", LoginAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Login)
            .WithName("Login")
            .WithSummary("Authenticate and issue access/refresh cookies");

        auth.MapPost("/register", RegisterAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Login)
            .WithName("Register")
            .WithSummary("Register a new global patient identity");

        auth.MapPost("/refresh", RefreshAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Login)
            .WithName("Refresh")
            .WithSummary("Rotate refresh token and issue a new access cookie");

        auth.MapPost("/switch-clinic", SwitchClinicAsync)
            // Authenticated identity only — NOT a clinic policy: this is how a user obtains a
            // tenant-scoped token for another clinic they are a member of.
            .RequireAuthorization()
            .WithName("SwitchClinic")
            .WithSummary("Re-issue a tenant-scoped token for another clinic the user is a member of");

        auth.MapGet("/me", MeAsync)
            .RequireAuthorization()
            .WithName("GetAuthMe")
            .WithSummary("Return the current identity, active clinic context, and memberships");

        auth.MapPost("/claim", ClaimAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Login)
            .WithName("ClaimAccount")
            .WithSummary("Complete an in-clinic claim: set password and enable app access");

        auth.MapPost("/phone-verification/request", RequestPhoneVerificationAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Login)
            .WithName("RequestPhoneVerification")
            .WithSummary("Send an SMS code to a reception-created phone (always 202, no enumeration)");

        auth.MapPost("/phone-verification/complete", CompletePhoneVerificationAsync)
            .AllowAnonymous()
            .RequireRateLimiting(Middleware.RateLimitingPolicies.Login)
            .WithName("CompletePhoneVerification")
            .WithSummary("Self-activate an offline account with the SMS code: set password, accept terms");

        auth.MapPost("/accept-terms", AcceptTermsAsync)
            .RequireAuthorization()
            .WithName("AcceptTerms")
            .WithSummary("Record acceptance of the current Terms / Privacy Policy for the signed-in user");

        auth.MapPost("/logout", LogoutAsync)
            .WithName("Logout")
            .WithSummary("Revoke refresh token and clear auth cookies");
        return group;
    }

    public sealed record ClaimAccountRequest(
        string Token,
        string Password,
        bool AcceptTerms = false,
        string? TermsVersion = null);

    public sealed class ClaimAccountRequestValidator : AbstractValidator<ClaimAccountRequest>
    {
        public ClaimAccountRequestValidator()
        {
            RuleFor(x => x.Token).NotEmpty().MaximumLength(200);
            RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
            this.RequireAcceptance(x => x.AcceptTerms, x => x.TermsVersion);
        }
    }

    private static async Task<IResult> ClaimAsync(
        ClaimAccountRequest request,
        IValidator<ClaimAccountRequest> validator,
        Application.Identity.Patients.IClaimAccountHandler handler,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        try
        {
            var userId = await handler.HandleAsync(
                new Application.Identity.Patients.ClaimAccountCommand(request.Token, request.Password, request.TermsVersion!),
                cancellationToken);
            return Results.Ok(new { userId });
        }
        catch (InvalidOperationException ex) when (
            ex.Message == Application.Identity.Patients.ActivatePatientAccessHandler.SharedIdentityMessage)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    /// <summary>Machine-readable ProblemDetails <c>code</c> on a register 409 when the phone has a reception-created record.</summary>
    public const string OfflineRecordExistsCode = "offline_record_exists";

    private static IResult SmsUnavailable() =>
        Results.Problem(
            title: "SMS verification is not available",
            detail: "SMS verification is not available",
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> RequestPhoneVerificationAsync(
        RequestPhoneVerificationRequest request,
        IValidator<RequestPhoneVerificationRequest> validator,
        Application.Identity.Patients.IRequestPhoneVerificationHandler handler,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        try
        {
            await handler.HandleAsync(
                new Application.Identity.Patients.RequestPhoneVerificationCommand(request.Phone),
                cancellationToken);
        }
        catch (Application.Identity.Patients.PhoneVerificationUnavailableException)
        {
            return SmsUnavailable();
        }

        // Identical for known, unknown and throttled phones.
        return Results.Accepted(value: new { status = "code_sent_if_eligible" });
    }

    private static async Task<IResult> CompletePhoneVerificationAsync(
        CompletePhoneVerificationRequest request,
        IValidator<CompletePhoneVerificationRequest> validator,
        Application.Identity.Patients.ICompletePhoneVerificationHandler handler,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        try
        {
            var userId = await handler.HandleAsync(
                new Application.Identity.Patients.CompletePhoneVerificationCommand(
                    request.Phone, request.Code, request.Password, request.TermsVersion!),
                cancellationToken);
            return Results.Ok(new { userId });
        }
        catch (Application.Identity.Patients.PhoneVerificationUnavailableException)
        {
            return SmsUnavailable();
        }
        catch (Application.Identity.Patients.InvalidPhoneVerificationException ex)
        {
            return Results.Problem(
                title: ex.Message,
                detail: ex.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> MeAsync(
        HttpContext httpContext,
        AppDbContext db,
        IMembershipDirectory membershipDirectory,
        CancellationToken cancellationToken)
    {
        var userIdRaw = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdRaw, out var userId))
        {
            return Results.Unauthorized();
        }

        var user = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var memberships = await membershipDirectory.GetActiveMembershipsAsync(userId, cancellationToken);
        var summaries = memberships
            .Select(m => new ClinicMembershipSummary(m.ClinicId, m.ClinicName, m.Role.ToString()))
            .ToList();

        Guid? clinicId = null;
        var clinicClaim = httpContext.User.FindFirstValue(JwtTenantProvider.ClinicIdClaimType);
        if (Guid.TryParse(clinicClaim, out var parsedClinic))
        {
            clinicId = parsedClinic;
        }

        var roles = httpContext.User.FindAll(ClaimTypes.Role)
            .Select(c => c.Value)
            .Distinct()
            .ToList();

        return Results.Ok(new AuthUserResponse(user.Id, roles, clinicId, summaries, LegalDocuments.NeedsAcceptance(user.TermsVersion)));
    }

    // Registration is anonymous. The global User identity lives in a non-tenant table (no RLS), so
    // it is created on the RLS-enforced AppDbContext. The optional QR/subdomain Patient membership,
    // however, is a clinic-scoped row created before the user has any clinic_id claim — under the
    // app role app.current_clinic is empty and the RLS WITH CHECK would reject it. That membership
    // is therefore written through the BYPASSRLS PrivilegedDbContext (a legitimate onboarding
    // cross-tenant write) and pinned to the requested clinic. Do NOT move the membership insert back
    // onto AppDbContext: production RLS blocks it even though superuser-run tests pass.
    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        IValidator<RegisterRequest> validator,
        AppDbContext db,
        PrivilegedDbContext privileged,
        IPasswordHasher passwordHasher,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        var normalized = request.EmailOrPhone.Trim().ToLowerInvariant();
        var existing = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.EmailOrPhone == normalized, cancellationToken);
        if (existing is not null)
        {
            if (!existing.HasAppAccess)
            {
                return Results.Problem(
                    title: "Account exists — verify your phone",
                    detail: "This phone already has a record created by a clinic. Verify your phone number by SMS to activate your account.",
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["code"] = OfflineRecordExistsCode });
            }

            return Results.Conflict(new { title = "Account already exists." });
        }

        Clinic? joinClinic = null;
        if (request.ClinicId is { } clinicId)
        {
            // Optional clinic on register is for QR/subdomain onboarding (FR-007) — creates a
            // Patient membership. Authoritative tenant scope still comes from the JWT after login.
            joinClinic = await db.Clinics.FirstOrDefaultAsync(
                c => c.Id == clinicId && c.Status == ClinicStatus.Active,
                cancellationToken);
            if (joinClinic is null)
            {
                return Results.NotFound(new { title = "Clinic not found." });
            }
        }

        var user = new User
        {
            EmailOrPhone = normalized,
            PasswordHash = passwordHasher.Hash(request.Password),
            TermsAcceptedAt = DateTime.UtcNow,
            TermsVersion = request.TermsVersion
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(cancellationToken);

        if (joinClinic is not null)
        {
            var membership = new ClinicMembership
            {
                ClinicId = joinClinic.Id,
                UserId = user.Id,
                Role = ClinicRole.Patient,
                Status = MembershipStatus.Active
            };
            if (membership.ClinicId != joinClinic.Id)
            {
                throw new InvalidOperationException(
                    $"Registration onboarding write refused: membership.ClinicId {membership.ClinicId} " +
                    $"does not match the target clinic {joinClinic.Id}.");
            }

            privileged.ClinicMemberships.Add(membership);
            await privileged.SaveChangesAsync(cancellationToken);
        }

        return Results.Created("/api/v1/auth/register", new AuthUserResponse(user.Id, Array.Empty<string>()));
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        HttpContext httpContext,
        IValidator<LoginRequest> validator,
        AppDbContext db,
        IMembershipDirectory membershipDirectory,
        IPasswordHasher passwordHasher,
        ITokenService tokenService,
        CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(validation.ToDictionary());
        }

        var normalized = request.EmailOrPhone.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.EmailOrPhone == normalized, cancellationToken);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        if (user.IsLocked(DateTime.UtcNow))
        {
            return Results.Problem(
                title: "Account locked",
                detail: "Too many failed login attempts. Try again later.",
                statusCode: StatusCodes.Status423Locked);
        }

        // A reception-created (offline) account has no credentials until claimed in clinic (FR-120/124):
        // there is nothing to verify, so it cannot be used to log in.
        if (!user.HasAppAccess || string.IsNullOrEmpty(user.PasswordHash))
        {
            return Results.Unauthorized();
        }

        if (!passwordHasher.Verify(request.Password, user.PasswordHash))
        {
            user.FailedLoginAttempts += 1;
            if (user.FailedLoginAttempts >= MaxFailedAttempts)
            {
                user.LockedUntil = DateTime.UtcNow.Add(LockoutDuration);
                user.FailedLoginAttempts = 0;
            }

            await db.SaveChangesAsync(cancellationToken);
            return Results.Unauthorized();
        }

        user.FailedLoginAttempts = 0;
        user.LockedUntil = null;
        await db.SaveChangesAsync(cancellationToken);

        // Cross-clinic read via the privileged directory: at login there is no tenant context yet.
        var memberships = await membershipDirectory.GetActiveMembershipsAsync(user.Id, cancellationToken);

        Guid? clinicId;
        List<string> roles;
        if (request.ClinicId is { } requestedClinic)
        {
            // Explicit clinic → only the roles the user actually holds IN THAT clinic.
            roles = memberships
                .Where(m => m.ClinicId == requestedClinic)
                .Select(m => m.Role.ToString())
                .Distinct()
                .ToList();

            if (roles.Count == 0 && !user.IsSuperAdmin)
            {
                // Never mint a token scoped to a clinic the user is not an active member of.
                return Results.Forbid();
            }

            clinicId = requestedClinic;
        }
        else
        {
            var distinctClinics = memberships.Select(m => m.ClinicId).Distinct().ToList();
            if (distinctClinics.Count == 1)
            {
                clinicId = distinctClinics[0];
                roles = memberships
                    .Where(m => m.ClinicId == clinicId)
                    .Select(m => m.Role.ToString())
                    .Distinct()
                    .ToList();
            }
            else
            {
                // 0 or >1 memberships → identity-only token; client picks a clinic via /switch-clinic.
                clinicId = null;
                roles = new List<string>();
            }
        }

        if (user.IsSuperAdmin)
        {
            roles.Add(Roles.SuperAdmin);
        }

        var tokens = await tokenService.IssueAsync(user, clinicId, roles, cancellationToken);
        tokenService.WriteAuthCookies(httpContext.Response, tokens);

        var summaries = memberships
            .Select(m => new ClinicMembershipSummary(m.ClinicId, m.ClinicName, m.Role.ToString()))
            .ToList();

        return Results.Ok(new AuthUserResponse(user.Id, roles, clinicId, summaries, LegalDocuments.NeedsAcceptance(user.TermsVersion)));
    }

    private static async Task<IResult> SwitchClinicAsync(
        SwitchClinicRequest request,
        HttpContext httpContext,
        AppDbContext db,
        IMembershipDirectory membershipDirectory,
        ITokenService tokenService,
        CancellationToken cancellationToken)
    {
        var userIdRaw = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContext.User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdRaw, out var userId))
        {
            return Results.Unauthorized();
        }

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        // Validate against ClinicMembership — only roles backed by an active membership are issued.
        var roles = (await membershipDirectory.GetActiveRolesAsync(userId, request.ClinicId, cancellationToken))
            .ToList();
        if (roles.Count == 0 && !user.IsSuperAdmin)
        {
            return Results.Forbid();
        }

        if (user.IsSuperAdmin)
        {
            roles.Add(Roles.SuperAdmin);
        }

        var tokens = await tokenService.IssueAsync(user, request.ClinicId, roles, cancellationToken);
        tokenService.WriteAuthCookies(httpContext.Response, tokens);

        var memberships = await membershipDirectory.GetActiveMembershipsAsync(userId, cancellationToken);
        var summaries = memberships
            .Select(m => new ClinicMembershipSummary(m.ClinicId, m.ClinicName, m.Role.ToString()))
            .ToList();

        return Results.Ok(new AuthUserResponse(user.Id, roles, request.ClinicId, summaries, LegalDocuments.NeedsAcceptance(user.TermsVersion)));
    }

    private static async Task<IResult> RefreshAsync(
        HttpContext httpContext,
        ITokenService tokenService,
        CancellationToken cancellationToken)
    {
        if (!httpContext.Request.Cookies.TryGetValue(TokenService.RefreshCookieName, out var refresh)
            || string.IsNullOrWhiteSpace(refresh))
        {
            return Results.Unauthorized();
        }

        var pair = await tokenService.RotateRefreshAsync(refresh, cancellationToken);
        if (pair is null)
        {
            tokenService.ClearAuthCookies(httpContext.Response);
            return Results.Unauthorized();
        }

        tokenService.WriteAuthCookies(httpContext.Response, pair);
        return Results.Ok(new { refreshed = true });
    }

    // Generic acceptance gate: staff accounts are provisioned without the person ever seeing the Terms,
    // and a LegalDocuments.CurrentVersion bump invalidates everyone's prior acceptance. Login/me expose
    // TermsAcceptanceRequired; the web app blocks until this endpoint records the current version.
    // Users is a global (non-tenant) table, so the RLS-enforced AppDbContext is correct here.
    private static async Task<IResult> AcceptTermsAsync(
        AcceptTermsRequest request,
        HttpContext httpContext,
        IValidator<AcceptTermsRequest> validator,
        AppDbContext db,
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

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        user.TermsAcceptedAt = DateTime.UtcNow;
        user.TermsVersion = request.TermsVersion;
        await db.SaveChangesAsync(cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext httpContext,
        ITokenService tokenService,
        CancellationToken cancellationToken)
    {
        if (httpContext.Request.Cookies.TryGetValue(TokenService.RefreshCookieName, out var refresh)
            && !string.IsNullOrWhiteSpace(refresh))
        {
            await tokenService.RevokeRefreshAsync(refresh, cancellationToken);
        }

        tokenService.ClearAuthCookies(httpContext.Response);
        return Results.NoContent();
    }
}
