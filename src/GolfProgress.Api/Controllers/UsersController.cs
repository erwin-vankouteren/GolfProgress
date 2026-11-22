using GolfProgress.Api.Contracts.Users;
using GolfProgress.Api.ErrorHandling;
using GolfProgress.Api.OpenApi;
using GolfProgress.Api.Security;
using GolfProgress.Api.Services;
using GolfProgress.Domain.Entities;
using GolfProgress.Domain.Enums;
using GolfProgress.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace GolfProgress.Api.Controllers;

[Authorize]
[ApiController]
public sealed class UsersController : ControllerBase
{
    private readonly GolfProgressDbContext _db;
    private readonly IPasswordHasher<User> _hasher;
    private readonly LoginThrottle _passwordThrottle;
    private readonly AccountDeletionService _accountDeletion;
    private readonly ILogger<UsersController> _logger;
    private readonly PlanService _plans;
    private readonly GolfProgress.Api.Services.Payments.StripeSubscriptions _stripe;
    private readonly GolfProgress.Api.Services.Payments.GooglePlaySubscriptions _googlePlay;

    public UsersController(
        GolfProgressDbContext db,
        IPasswordHasher<User> hasher,
        LoginThrottle passwordThrottle,
        AccountDeletionService accountDeletion,
        ILogger<UsersController> logger,
        PlanService plans,
        GolfProgress.Api.Services.Payments.StripeSubscriptions stripe,
        GolfProgress.Api.Services.Payments.GooglePlaySubscriptions googlePlay)
    {
        _plans = plans;
        _stripe = stripe;
        _googlePlay = googlePlay;
        _db = db;
        _hasher = hasher;
        _passwordThrottle = passwordThrottle;
        _accountDeletion = accountDeletion;
        _logger = logger;
    }

    // GET /me
    //
    // Replaces GET /users/{id}, which was gated on [Authorize(Roles = "admin")]
    // while no role claim is ever issued, so it answered 403 to every caller
    // including the owner of the record. Callers only ever need their own profile,
    // and scoping the lookup to the token removes the need for a role at all.
    [HttpGet("/me", Name = "getMe")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserResponse>> GetCurrent(CancellationToken ct)
    {
        var userId = User.GetUserId();

        var user = await _db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.UserId == userId, ct);

        if (user is null) return NotFound();

        return Ok(ToResponse(user, await HasStudentsAsync(user.UserId, ct), await _plans.ForAsync(user, ct)));
    }

    // PATCH /me
    //
    // Updates the caller's profile and preferences (#82): the onboarding after
    // registration and the Profile screens. Only the fields in the body change; see
    // UpdateMeRequest. Email isn't editable here, since changing it needs verification.
    [HttpPatch("/me", Name = "updateMe")]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserResponse>> UpdateCurrent([FromBody] UpdateMeRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();

        var user = await _db.Users.FirstOrDefaultAsync(u => u.UserId == userId, ct);
        if (user is null) return NotFound();

        // Values were checked by UpdateMeRequest.Validate before this runs.
        var changed = false;

        if (request.Sent(nameof(request.DisplayName)))
            changed |= Update(user.DisplayName, request.DisplayName!.Trim(), v => user.DisplayName = v);

        if (request.Sent(nameof(request.Timezone)))
            changed |= Update(user.Timezone, request.Timezone, v => user.Timezone = v);

        if (request.Sent(nameof(request.Units)))
        {
            UpdateMeRequest.TryParseName<Units>(request.Units, out var units);
            changed |= Update(user.Units, units, v => user.Units = v);
        }

        if (request.Sent(nameof(request.TrackingMode)))
        {
            UpdateMeRequest.TryParseName<TrackingMode>(request.TrackingMode, out var mode);
            changed |= Update(user.TrackingMode, mode, v => user.TrackingMode = v);
        }

        if (request.Sent(nameof(request.Language)))
        {
            AppLanguage? language = UpdateMeRequest.TryParseName<AppLanguage>(request.Language, out var chosen) ? chosen : null;
            changed |= Update(user.Language, language, v => user.Language = v);
        }

        if (request.Sent(nameof(request.GoalFocus)))
        {
            // Stored by the enum's own spelling, whatever case was sent.
            var areas = request.GoalFocus!
                .Select(f => { UpdateMeRequest.TryParseName<GoalFocusArea>(f, out var a); return a.ToString(); })
                .ToList();

            if (!areas.SequenceEqual(user.GoalFocus))
            {
                user.GoalFocus = areas;
                changed = true;
            }
        }

        if (request.Sent(nameof(request.HandicapIndex)))
            changed |= Update(user.HandicapIndex, request.HandicapIndex, v => user.HandicapIndex = v);

        if (request.Sent(nameof(request.Typical18Score)))
            changed |= Update(user.Typical18Score, request.Typical18Score, v => user.Typical18Score = v);

        if (request.Sent(nameof(request.EmailFeedbackDigest)))
            changed |= Update(user.EmailFeedbackDigest, request.EmailFeedbackDigest!.Value, v => user.EmailFeedbackDigest = v);

        if (request.Sent(nameof(request.EmailCoachDigest)))
            changed |= Update(user.EmailCoachDigest, request.EmailCoachDigest!.Value, v => user.EmailCoachDigest = v);

        if (changed)
        {
            user.UpdatedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(ct);
        }

        return Ok(ToResponse(user, await HasStudentsAsync(user.UserId, ct), await _plans.ForAsync(user, ct)));
    }

    // POST /me/password
    //
    // Changes the password (#83). The current one must be given; a wrong one is a 400
    // rather than a 401, so the app doesn't sign the user out. Attempts share the
    // per-user limit with DELETE /me. Every other session is ended: their refresh tokens
    // are revoked, so those devices sign out at their next refresh, while this device's
    // session (the "sid" its access token carries) is kept.
    [HttpPost("/me/password", Name = "changePassword")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ResponseHeader(StatusCodes.Status429TooManyRequests, "Retry-After", "integer", "Seconds to wait before retrying.")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();

        if (!_passwordThrottle.TryAcquireForUser(userId, out var retryAfter))
        {
            if (retryAfter is { } wait)
                Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();

            return StatusCode(StatusCodes.Status429TooManyRequests);
        }

        // ActiveUserCheck has already confirmed the user exists.
        var user = await _db.Users.FirstAsync(u => u.UserId == userId, ct);

        if (string.IsNullOrWhiteSpace(user.PasswordHash) ||
            _hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
        {
            return this.FieldError(nameof(request.CurrentPassword), "The current password is incorrect.");
        }

        if (PasswordPolicy.Check(request.NewPassword, user.Email) is { } problem)
            return this.FieldError(nameof(request.NewPassword), problem);

        if (request.NewPassword == request.CurrentPassword)
            return this.FieldError(nameof(request.NewPassword), "Choose a password different from the current one.");

        var now = DateTimeOffset.UtcNow;
        user.PasswordHash = _hasher.HashPassword(user, request.NewPassword);
        user.UpdatedAt = now;

        // A token issued before sessions were recorded has no sid: every session ends,
        // this one included, and the app signs in again at its next refresh.
        var currentSession = User.GetSessionId();
        var otherSessions = await _db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.RefreshTokenId != currentSession)
            .ToListAsync(ct);

        foreach (var token in otherSessions)
        {
            token.RevokedAt = now;
            token.ReasonRevoked = "PasswordChanged";
        }

        _db.Events.Add(new EventLog
        {
            EventLogId = Guid.NewGuid(),
            UserId = userId,
            EventType = "PasswordChanged",
            PayloadJson = JsonDocument.Parse(JsonSerializer.Serialize(new { sessionsEnded = otherSessions.Count })),
            CreatedAt = now
        });

        // One save: the new password and the ended sessions take effect together.
        await _db.SaveChangesAsync(ct);

        return NoContent();
    }

    // DELETE /me
    //
    // Deletes the account and everything in it (#84), confirmed with the password. The
    // App Store and Google Play require it. Every device is signed out: the refresh
    // tokens are deleted, and ActiveUserCheck rejects the access tokens still in use.
    // A wrong password is a 400 rather than a 401, so the app doesn't sign the user out.
    // The web app then calls POST /auth/logout, which clears its refresh cookie.
    [HttpDelete("/me", Name = "deleteMe")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ResponseHeader(StatusCodes.Status429TooManyRequests, "Retry-After", "integer", "Seconds to wait before retrying.")]
    public async Task<IActionResult> DeleteCurrent([FromBody] DeleteAccountRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();

        if (!_passwordThrottle.TryAcquireForUser(userId, out var retryAfter))
        {
            if (retryAfter is { } wait)
                Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();

            return StatusCode(StatusCodes.Status429TooManyRequests);
        }

        // ActiveUserCheck has already confirmed the user exists.
        var user = await _db.Users.AsNoTracking().FirstAsync(u => u.UserId == userId, ct);

        if (string.IsNullOrWhiteSpace(user.PasswordHash) ||
            _hasher.VerifyHashedPassword(user, user.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
        {
            return this.FieldError(nameof(request.Password), "The password is incorrect.");
        }

        // Nobody should keep paying for an account that's gone (#310, #311): if Stripe or Google
        // Play can't be reached, nothing is deleted and they can try again. A Play subscription
        // stops renewing and lasts to the end of its period; a Stripe one ends at once.
        try
        {
            await _stripe.CancelAllAsync(userId, ct);
            await _googlePlay.CancelAllAsync(userId, ct);
        }
        catch (Exception e) when (e is Stripe.StripeException or Google.GoogleApiException or HttpRequestException)
        {
            _logger.LogWarning(e, "Couldn't cancel the subscription of account {UserId} before deleting it.", userId);
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Your subscription couldn't be cancelled, so your account wasn't deleted. Please try again.");
        }

        await _accountDeletion.DeleteAsync(userId, ct);

        // The only record left that the account existed. The id is a random GUID,
        // with nothing personal left to link it to.
        _logger.LogInformation("Account {UserId} deleted at the user's request.", userId);

        return NoContent();
    }

    private static bool Update<T>(T current, T value, Action<T> set)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return false;
        set(value);
        return true;
    }

    // Clients show the Students section from this (#199).
    private Task<bool> HasStudentsAsync(Guid userId, CancellationToken ct) =>
        _db.CoachLinks.AnyAsync(l => l.CoachId == userId && l.EndedAt == null, ct);

    private static UserResponse ToResponse(User user, bool hasStudents, PlanState plan) => new()
    {
        UserId = user.UserId,
        Email = user.Email,
        DisplayName = user.DisplayName,
        Timezone = user.Timezone,
        Units = user.Units.ToString(),
        TrackingMode = user.TrackingMode.ToString(),
        Language = user.Language?.ToString(),
        HandicapIndex = user.HandicapIndex,
        Typical18Score = user.Typical18Score,
        GoalFocus = user.GoalFocus ?? new List<string>(),
        CreatedAt = user.CreatedAt,
        UpdatedAt = user.UpdatedAt,
        HasStudents = hasStudents,
        EmailFeedbackDigest = user.EmailFeedbackDigest,
        EmailCoachDigest = user.EmailCoachDigest,
        Plan = plan.Plan.ToString(),
        TrialEndsAt = plan.TrialEndsAt,
        Coaching = plan.Coaching,
        Subscription = SubscriptionResponse.From(plan),
    };
}
