using GolfProgress.Api.Configuration;
using GolfProgress.Api.Contracts.Users;
using GolfProgress.Api.ErrorHandling;
using GolfProgress.Api.Security;
using GolfProgress.Api.Services.Payments;
using GolfProgress.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Stripe;
using System.Text.Json;

namespace GolfProgress.Api.Controllers;

/// <summary>
/// Subscribing (docs/payments.md → "API"): on the web with Stripe (#310), whose checkout and
/// Customer Portal the web app sends the user to and whose webhook tells the API what
/// changed; and in the Android app with Google Play (#311). The plan itself is on GET /me.
/// </summary>
[Authorize]
[ApiController]
public sealed class SubscriptionsController : ControllerBase
{
    /// <summary>The 409's problem type: subscribed already, here or in the other store.</summary>
    public const string AlreadySubscribedType = "https://golfprogress.app/problems/already-subscribed";

    /// <summary>The 409's problem type: a Play purchase made for another GolfProgress account.</summary>
    public const string OtherAccountType = "https://golfprogress.app/problems/purchase-of-another-account";

    private readonly StripeSubscriptions _stripe;
    private readonly GooglePlaySubscriptions _googlePlay;

    public SubscriptionsController(StripeSubscriptions stripe, GooglePlaySubscriptions googlePlay)
    {
        _stripe = stripe;
        _googlePlay = googlePlay;
    }

    // GET /subscription/prices
    //
    // 503 while subscribing on the web isn't set up.
    [HttpGet("/subscription/prices", Name = "getSubscriptionPrices")]
    [ProducesResponseType<SubscriptionPricesResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<SubscriptionPricesResponse>> Prices(CancellationToken ct) =>
        await _stripe.PricesAsync(ct) is { } prices
            ? Ok(new SubscriptionPricesResponse
            {
                Currency = prices.Currency,
                PremiumMonth = prices.PremiumMonth,
                PremiumYear = prices.PremiumYear,
                CoachingMonth = prices.CoachingMonth,
                CoachingYear = prices.CoachingYear,
            })
            : NotAvailable();

    // POST /me/subscription/checkout
    //
    // A Stripe Checkout page for the subscription, with Coaching if asked. 409 for someone
    // subscribed already, here or in Google Play: they change it where they bought it.
    [HttpPost("/me/subscription/checkout", Name = "startCheckout")]
    [ProducesResponseType<RedirectResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<RedirectResponse>> Checkout([FromBody] CheckoutRequest request, CancellationToken ct)
    {
        // By name only: Enum.TryParse would also take "7".
        var period = Enum.GetValues<SubscriptionPeriod>().Cast<SubscriptionPeriod?>()
            .FirstOrDefault(p => string.Equals(p.ToString(), request.Period, StringComparison.OrdinalIgnoreCase));
        if (period is null) return this.FieldError(nameof(request.Period), "period must be Month or Year.");
        var (url, problem) = await _stripe.StartCheckoutAsync(User.GetUserId(), period.Value, request.Coaching, ct);
        return problem switch
        {
            CheckoutProblem.NotAvailable => NotAvailable(),
            CheckoutProblem.AlreadySubscribed => AlreadySubscribed(),
            _ => Ok(new RedirectResponse { Url = url! }),
        };
    }

    // POST /me/subscription/portal
    //
    // Stripe's Customer Portal: change the period, add or remove Coaching, cancel, invoices.
    // 404 for someone who never subscribed on the web.
    [HttpPost("/me/subscription/portal", Name = "openSubscriptionPortal")]
    [ProducesResponseType<RedirectResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<RedirectResponse>> Portal(CancellationToken ct)
    {
        if (!_stripe.Available) return NotAvailable();
        return await _stripe.PortalAsync(User.GetUserId(), ct) is { } url ? Ok(new RedirectResponse { Url = url }) : NotFound();
    }

    // POST /me/subscription/google-play
    //
    // A subscription bought in the Android app: the API checks the token with Google Play,
    // records it and acknowledges it. Sending the same token again is harmless, so the app
    // sends any purchase it hasn't seen acknowledged yet. 409 for someone subscribed already
    // (the purchase stays unacknowledged, so Play refunds it), or for a purchase made for
    // another account.
    [HttpPost("/me/subscription/google-play", Name = "recordGooglePlayPurchase")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GooglePlay([FromBody] GooglePlayPurchaseRequest request, CancellationToken ct) =>
        await _googlePlay.RecordAsync(User.GetUserId(), request.PurchaseToken, ct) switch
        {
            PlayPurchaseOutcome.NotAvailable => NotAvailable(),
            PlayPurchaseOutcome.Invalid => this.FieldError(nameof(request.PurchaseToken), "Google Play doesn't know this purchase."),
            PlayPurchaseOutcome.OtherAccount => Problem(statusCode: StatusCodes.Status409Conflict,
                title: "This purchase was made for another account.", type: OtherAccountType),
            PlayPurchaseOutcome.AlreadySubscribed => AlreadySubscribed(),
            _ => NoContent(),
        };

    private ObjectResult NotAvailable() =>
        Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Subscribing isn't available yet.");

    private ObjectResult AlreadySubscribed() =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "You already have a subscription.", type: AlreadySubscribedType);
}

/// <summary>
/// Stripe's webhook (#310): which subscription changed. Anonymous, but every event's
/// signature is checked against the endpoint's secret; anything else is a 400.
/// </summary>
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class StripeWebhookController : ControllerBase
{
    private readonly StripeSubscriptions _subscriptions;
    private readonly IStripeGateway _stripe;
    private readonly StripeOptions _options;
    private readonly ILogger<StripeWebhookController> _logger;

    public StripeWebhookController(
        StripeSubscriptions subscriptions,
        IStripeGateway stripe,
        IOptions<PaymentsOptions> options,
        ILogger<StripeWebhookController> logger)
    {
        _subscriptions = subscriptions;
        _stripe = stripe;
        _options = options.Value.Stripe;
        _logger = logger;
    }

    // POST /webhooks/stripe
    [AllowAnonymous]
    [HttpPost("/webhooks/stripe")]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.WebhookSecret)) return StatusCode(StatusCodes.Status503ServiceUnavailable);

        string json;
        using (var reader = new StreamReader(Request.Body)) json = await reader.ReadToEndAsync(ct);

        Event stripeEvent;
        try
        {
            stripeEvent = _stripe.ParseWebhook(json, Request.Headers["Stripe-Signature"].ToString(), _options.WebhookSecret);
        }
        catch (StripeException e)
        {
            _logger.LogWarning("Refused a Stripe webhook: {Reason}", e.Message);
            return BadRequest();
        }

        var subscriptionId = stripeEvent.Data.Object switch
        {
            Stripe.Subscription s => s.Id,
            Stripe.Checkout.Session { Mode: "subscription" } session => session.SubscriptionId,
            _ => null,
        };
        // Other events need nothing: a failed payment shows as the subscription's status.
        if (subscriptionId is not null) await _subscriptions.SyncAsync(subscriptionId, ct);
        return Ok();
    }
}
/// <summary>
/// Google Play's real-time developer notifications (#311), pushed by a Pub/Sub subscription:
/// which purchase changed. Anonymous, but every push carries a token Google signed for our
/// push subscription; anything else is a 401. A message that can't be used is still answered
/// 200, so Pub/Sub doesn't send it again and again; a failure reaching Play is a 500, so it does.
/// </summary>
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class GooglePlayWebhookController : ControllerBase
{
    // voidedPurchaseNotification's productType for a subscription.
    private const int SubscriptionProductType = 1;

    private readonly GooglePlaySubscriptions _subscriptions;
    private readonly IGooglePlayGateway _play;
    private readonly GooglePlayOptions _options;
    private readonly ILogger<GooglePlayWebhookController> _logger;

    public GooglePlayWebhookController(
        GooglePlaySubscriptions subscriptions,
        IGooglePlayGateway play,
        IOptions<PaymentsOptions> options,
        ILogger<GooglePlayWebhookController> logger)
    {
        _subscriptions = subscriptions;
        _play = play;
        _options = options.Value.GooglePlay;
        _logger = logger;
    }

    // POST /webhooks/google-play
    [AllowAnonymous]
    [HttpPost("/webhooks/google-play")]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (!_options.Configured || !_options.PushConfigured) return StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!await _play.IsFromPubSubAsync(Request.Headers.Authorization.ToString(), ct)) return Unauthorized();

        string? token;
        try
        {
            using var push = await JsonDocument.ParseAsync(Request.Body, cancellationToken: ct);
            var data = push.RootElement.GetProperty("message").GetProperty("data").GetString();
            using var notification = JsonDocument.Parse(Convert.FromBase64String(data ?? ""));
            var root = notification.RootElement;

            if (root.TryGetProperty("packageName", out var package) && package.GetString() != _options.PackageName)
            {
                _logger.LogWarning("Ignored a Google Play notification for another app: {PackageName}", package.GetString());
                return Ok();
            }
            token = TokenOf(root);
        }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            _logger.LogWarning("Ignored a Google Play notification that couldn't be read: {Reason}", e.Message);
            return Ok();
        }

        // Other notifications (a test notification, one-time products) need nothing.
        if (token is not null) await _subscriptions.SyncAsync(token, ct);
        return Ok();
    }

    private static string? TokenOf(JsonElement notification)
    {
        if (notification.TryGetProperty("subscriptionNotification", out var subscription))
            return subscription.GetProperty("purchaseToken").GetString();
        // A refund or chargeback: the purchase is revoked, as reading it shows.
        if (notification.TryGetProperty("voidedPurchaseNotification", out var voided)
            && voided.TryGetProperty("productType", out var type) && type.GetInt32() == SubscriptionProductType)
            return voided.GetProperty("purchaseToken").GetString();
        return null;
    }
}
