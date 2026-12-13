using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Plantry.Identity.Application;
using Plantry.Identity.Domain;
using Plantry.Identity.Infrastructure;
using Plantry.SharedKernel;
using Plantry.SharedKernel.Domain;
using Plantry.SharedKernel.Tenancy;
using Plantry.Web.Tenancy;

namespace Plantry.Web.Api;

internal static class AuthEndpoints
{
    public const string XsrfCookieName = "XSRF-TOKEN";

    public static RouteGroupBuilder MapAuthEndpoints(this RouteGroupBuilder v1)
    {
        var group = v1.MapGroup("/auth").WithTags("Auth");

        group.MapGet("/session", GetSessionAsync)
            .AllowAnonymous()
            .WithName("GetAuthSession")
            .Produces<SessionResponse>(StatusCodes.Status200OK);

        group.MapPost("/login", LoginAsync)
            .AllowAnonymous()
            .WithName("PostAuthLogin")
            .Produces<SessionResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status423Locked);

        group.MapPost("/register", RegisterAsync)
            .AllowAnonymous()
            .WithName("PostAuthRegister")
            .Produces<SessionResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/logout", LogoutAsync)
            .RequireAuthorization()
            .WithName("PostAuthLogout")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/invites/{token}", ValidateInviteAsync)
            .AllowAnonymous()
            .WithName("GetAuthInvite")
            .Produces<InviteValidationResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone);

        group.MapPost("/join", JoinAsync)
            .AllowAnonymous()
            .WithName("PostAuthJoin")
            .Produces<SessionResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status410Gone);

        return group;
    }

    private static async Task<IResult> GetSessionAsync(
        HttpContext http,
        UserManager<AppUser> userManager,
        IHouseholdRepository householdRepository,
        TenantContext tenant,
        PlantryIdentityDbContext identityDb,
        IAntiforgery antiforgery,
        IWebHostEnvironment env,
        CancellationToken ct)
    {
        var response = await BuildSessionResponseAsync(
            http, userManager, householdRepository, tenant, identityDb, antiforgery, env, ct);
        return TypedResults.Ok(response);
    }

    private static async Task<IResult> LoginAsync(
        [FromBody] LoginRequest request,
        HttpContext http,
        SignInManager<AppUser> signInManager,
        UserManager<AppUser> userManager,
        IHouseholdRepository householdRepository,
        TenantContext tenant,
        PlantryIdentityDbContext identityDb,
        IAntiforgery antiforgery,
        IWebHostEnvironment env,
        CancellationToken ct)
    {
        var errors = ValidateLogin(request);
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var result = await signInManager.PasswordSignInAsync(
            request.Email.Trim(),
            request.Password,
            request.RememberMe,
            lockoutOnFailure: true);

        if (result.IsLockedOut)
        {
            return ApiProblem.Create(
                StatusCodes.Status423Locked,
                "Account locked",
                "Account locked. Try again later.",
                "account_locked");
        }

        if (!result.Succeeded)
        {
            return ApiProblem.Create(
                StatusCodes.Status401Unauthorized,
                "Invalid credentials",
                "Invalid email or password.",
                "invalid_credentials");
        }

        var user = await userManager.FindByEmailAsync(request.Email.Trim());
        if (user is not null)
            http.User = await signInManager.CreateUserPrincipalAsync(user);

        var response = await BuildSessionResponseAsync(
            http, userManager, householdRepository, tenant, identityDb, antiforgery, env, ct);
        return TypedResults.Ok(response);
    }

    private static async Task<IResult> RegisterAsync(
        [FromBody] RegisterRequest request,
        HttpContext http,
        UserManager<AppUser> userManager,
        SignInManager<AppUser> signInManager,
        IHouseholdRepository householdRepository,
        IEnumerable<IReferenceDataSeeder> seeders,
        TenantContext tenant,
        PlantryIdentityDbContext identityDb,
        IClock clock,
        IAntiforgery antiforgery,
        IWebHostEnvironment env,
        CancellationToken ct)
    {
        var errors = ValidateRegister(request);
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var email = request.Email.Trim();
        if (await userManager.FindByEmailAsync(email) is not null)
        {
            return ApiProblem.Create(
                StatusCodes.Status409Conflict,
                "Email already in use",
                "An account with this email already exists.",
                "email_already_exists");
        }

        var cmd = new RegisterHouseholdCommand(
            request.HouseholdName.Trim(), clock, householdRepository, seeders, tenant);
        var result = await cmd.ExecuteAsync(ct);
        if (result.IsFailure)
        {
            return ApiProblem.Create(
                StatusCodes.Status400BadRequest,
                "Registration failed",
                result.Error.Description,
                "household_registration_failed");
        }

        var user = new AppUser
        {
            UserName = email,
            Email = email,
            DisplayName = request.DisplayName.Trim(),
            HouseholdId = result.Value.Value,
        };

        var identityResult = await userManager.CreateAsync(user, request.Password);
        if (!identityResult.Succeeded)
        {
            var identityErrors = identityResult.Errors
                .GroupBy(e => e.Code.Contains("Password", StringComparison.OrdinalIgnoreCase) ? "password"
                    : e.Code.Contains("Email", StringComparison.OrdinalIgnoreCase) ? "email"
                    : string.Empty)
                .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
            return ApiProblem.Validation(identityErrors, "user_creation_failed");
        }

        await userManager.AddClaimAsync(user, new Claim(
            HouseholdIdClaims.ClaimType, result.Value.Value.ToString()));

        await signInManager.SignInAsync(user, isPersistent: false);
        http.User = await signInManager.CreateUserPrincipalAsync(user);

        var response = await BuildSessionResponseAsync(
            http, userManager, householdRepository, tenant, identityDb, antiforgery, env, ct);
        return TypedResults.Created("/api/v1/auth/session", response);
    }

    private static async Task<IResult> LogoutAsync(
        SignInManager<AppUser> signInManager)
    {
        await signInManager.SignOutAsync();
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ValidateInviteAsync(
        string token,
        HttpContext http,
        HouseholdInviteService invites,
        CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated == true)
        {
            return ApiProblem.Create(
                StatusCodes.Status409Conflict,
                "Already signed in",
                "Sign out before accepting an invite for a new account.",
                "already_authenticated");
        }

        var result = await invites.ValidateTokenAsync(token, ct);
        if (result.IsFailure)
        {
            return ApiProblem.Create(
                StatusCodes.Status410Gone,
                "Invite unavailable",
                string.IsNullOrWhiteSpace(result.Error.Description)
                    ? "This invite link is not valid."
                    : result.Error.Description,
                "invite_unavailable");
        }

        return TypedResults.Ok(new InviteValidationResponse(result.Value.Email));
    }

    private static async Task<IResult> JoinAsync(
        [FromBody] JoinRequest request,
        HttpContext http,
        SignInManager<AppUser> signInManager,
        HouseholdInviteService invites,
        JoinHouseholdCommand joinHousehold,
        UserManager<AppUser> userManager,
        IHouseholdRepository householdRepository,
        TenantContext tenant,
        PlantryIdentityDbContext identityDb,
        IAntiforgery antiforgery,
        IWebHostEnvironment env,
        CancellationToken ct)
    {
        if (http.User.Identity?.IsAuthenticated == true)
        {
            return ApiProblem.Create(
                StatusCodes.Status409Conflict,
                "Already signed in",
                "Sign out before accepting an invite for a new account.",
                "already_authenticated");
        }

        var validation = await invites.ValidateTokenAsync(request.Token ?? string.Empty, ct);
        if (validation.IsFailure)
        {
            return ApiProblem.Create(
                StatusCodes.Status410Gone,
                "Invite unavailable",
                string.IsNullOrWhiteSpace(validation.Error.Description)
                    ? "This invite link is not valid."
                    : validation.Error.Description,
                "invite_unavailable");
        }

        var errors = ValidateJoin(request);
        if (errors.Count > 0)
            return ApiProblem.Validation(errors);

        var email = request.Email.Trim();
        if (await userManager.FindByEmailAsync(email) is not null)
        {
            return ApiProblem.Create(
                StatusCodes.Status409Conflict,
                "Email already exists",
                "An account with this email already exists. Sign in instead, or ask the person who invited you to send the link to a new email.",
                "email_already_exists");
        }

        var join = await joinHousehold.ExecuteAsync(
            request.Token!,
            validation.Value.HouseholdId,
            email,
            request.DisplayName.Trim(),
            request.Password,
            ct);

        switch (join.Outcome)
        {
            case JoinOutcome.UserCreationFailed:
                var identityErrors = join.UserCreationErrors
                    .GroupBy(e => e.Code.Contains("Password", StringComparison.OrdinalIgnoreCase) ? "password"
                        : e.Code.Contains("Email", StringComparison.OrdinalIgnoreCase) ? "email"
                        : string.Empty)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());
                return ApiProblem.Validation(identityErrors, "user_creation_failed");

            case JoinOutcome.InviteUnavailable:
                return ApiProblem.Create(
                    StatusCodes.Status410Gone,
                    "Invite unavailable",
                    string.IsNullOrWhiteSpace(join.InviteError.Description)
                        ? "This invite link is not valid."
                        : join.InviteError.Description,
                    "invite_unavailable");

            case JoinOutcome.Succeeded:
                await signInManager.SignInAsync(join.User!, isPersistent: false);
                http.User = await signInManager.CreateUserPrincipalAsync(join.User!);
                var response = await BuildSessionResponseAsync(
                    http, userManager, householdRepository, tenant, identityDb, antiforgery, env, ct);
                return TypedResults.Created("/api/v1/auth/session", response);

            default:
                throw new InvalidOperationException($"Unhandled join outcome '{join.Outcome}'.");
        }
    }

    private static async Task<SessionResponse> BuildSessionResponseAsync(
        HttpContext http,
        UserManager<AppUser> userManager,
        IHouseholdRepository householdRepository,
        TenantContext tenant,
        PlantryIdentityDbContext identityDb,
        IAntiforgery antiforgery,
        IWebHostEnvironment env,
        CancellationToken ct)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        if (!string.IsNullOrEmpty(tokens.RequestToken))
        {
            http.Response.Cookies.Append(XsrfCookieName, tokens.RequestToken, new CookieOptions
            {
                HttpOnly = false,
                SameSite = SameSiteMode.Lax,
                Secure = http.Request.IsHttps,
                Path = "/",
            });
        }

        if (http.User.Identity?.IsAuthenticated != true)
        {
            return new SessionResponse(
                Authenticated: false,
                User: null,
                Household: null,
                CsrfToken: tokens.RequestToken ?? string.Empty,
                IsDevelopment: env.IsDevelopment());
        }

        var user = await userManager.GetUserAsync(http.User);
        SessionUserDto? userDto = user is null
            ? null
            : new SessionUserDto(user.Id, user.Email ?? string.Empty, user.DisplayName);

        SessionHouseholdDto? householdDto = null;
        var householdId = HouseholdIdClaims.TryResolve(http.User);
        if (householdId.HasValue)
        {
            // When authentication succeeded mid-request (login/register/join), RlsMiddleware ran
            // before the principal existed, so arm both TenantContext and identityDb before querying.
            if (tenant.HouseholdId != householdId.Value.Value)
            {
                tenant.Set(householdId.Value.Value);
                identityDb.SetHouseholdId(householdId.Value.Value);
            }

            var household = await householdRepository.FindAsync(householdId.Value, ct);
            householdDto = new SessionHouseholdDto(
                householdId.Value.Value,
                household?.Name ?? string.Empty);
        }

        return new SessionResponse(
            Authenticated: true,
            User: userDto,
            Household: householdDto,
            CsrfToken: tokens.RequestToken ?? string.Empty,
            IsDevelopment: env.IsDevelopment());
    }

    private static Dictionary<string, string[]> ValidateLogin(LoginRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.Email) || !new EmailAddressAttribute().IsValid(request.Email.Trim()))
            errors["email"] = ["A valid email address is required."];
        if (string.IsNullOrEmpty(request.Password))
            errors["password"] = ["Password is required."];
        return errors;
    }

    private static Dictionary<string, string[]> ValidateRegister(RegisterRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.HouseholdName) || request.HouseholdName.Trim().Length > 200)
            errors["householdName"] = ["Household name is required (max 200 characters)."];
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 100)
            errors["displayName"] = ["Display name is required (max 100 characters)."];
        if (string.IsNullOrWhiteSpace(request.Email) || !new EmailAddressAttribute().IsValid(request.Email.Trim()))
            errors["email"] = ["A valid email address is required."];
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length < 8)
            errors["password"] = ["Password must be at least 8 characters."];
        return errors;
    }

    private static Dictionary<string, string[]> ValidateJoin(JoinRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(request.DisplayName) || request.DisplayName.Trim().Length > 100)
            errors["displayName"] = ["Display name is required (max 100 characters)."];
        if (string.IsNullOrWhiteSpace(request.Email) || !new EmailAddressAttribute().IsValid(request.Email.Trim()))
            errors["email"] = ["A valid email address is required."];
        if (string.IsNullOrEmpty(request.Password) || request.Password.Length < 8)
            errors["password"] = ["Password must be at least 8 characters."];
        return errors;
    }
}

public sealed record SessionResponse(
    bool Authenticated,
    SessionUserDto? User,
    SessionHouseholdDto? Household,
    string CsrfToken,
    bool IsDevelopment);

public sealed record SessionUserDto(
    string Id,
    string Email,
    string DisplayName);

public sealed record SessionHouseholdDto(
    Guid Id,
    string Name);

public sealed record LoginRequest(
    string Email,
    string Password,
    bool RememberMe = false);

public sealed record RegisterRequest(
    string HouseholdName,
    string Email,
    string DisplayName,
    string Password);

public sealed record InviteValidationResponse(string Email);

public sealed record JoinRequest(
    string Token,
    string Email,
    string DisplayName,
    string Password);
