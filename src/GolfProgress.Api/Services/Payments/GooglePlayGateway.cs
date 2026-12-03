using System.Net;
using GolfProgress.Api.Configuration;
using Google;
using Google.Apis.AndroidPublisher.v3;
using Google.Apis.AndroidPublisher.v3.Data;
using Google.Apis.Auth;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Microsoft.Extensions.Options;

namespace GolfProgress.Api.Services.Payments;

/// <summary>
/// A subscription purchase as Play has it (<c>purchases.subscriptionsv2</c>), reduced to what
/// the API uses. One purchase token is one subscription product: <c>premium</c> or <c>coaching</c>.
/// </summary>
/// <param name="State">Play's <c>subscriptionState</c>, e.g. <c>SUBSCRIPTION_STATE_ACTIVE</c>.</param>
/// <param name="ProductId">The subscription: <c>premium</c> or <c>coaching</c>.</param>
/// <param name="BasePlanId">The base plan: <c>monthly</c> or <c>yearly</c>.</param>
/// <param name="ExpiryTime">When the period that's paid for ends.</param>
/// <param name="AutoRenewing">False once the user cancelled: it ends at <paramref name="ExpiryTime"/>.</param>
/// <param name="Acknowledged">Play refunds a purchase that isn't acknowledged within three days.</param>
/// <param name="AccountId">The <c>obfuscatedAccountId</c> the app bought it with: the user's id.</param>
/// <param name="LinkedPurchaseToken">The purchase this one replaces, after changing plan or resubscribing.</param>
public sealed record PlayPurchase(
    string State,
    string? ProductId,
    string? BasePlanId,
    DateTimeOffset? ExpiryTime,
    bool AutoRenewing,
    bool Acknowledged,
    string? AccountId,
    string? LinkedPurchaseToken);

/// <summary>
/// The calls the API makes to Google Play (#311), behind an interface so tests can stand in
/// for Google. Everything else is in <see cref="GooglePlaySubscriptions"/>.
/// </summary>
public interface IGooglePlayGateway
{
    /// <summary>The purchase as Play has it now; null when Play doesn't know the token.</summary>
    Task<PlayPurchase?> GetSubscriptionAsync(string purchaseToken, CancellationToken ct);

    Task AcknowledgeAsync(string productId, string purchaseToken, CancellationToken ct);

    /// <summary>Stops it renewing; it lasts until the end of the period that's paid for.</summary>
    Task CancelAsync(string productId, string purchaseToken, CancellationToken ct);

    /// <summary>
    /// Whether a webhook request comes from our Pub/Sub push subscription: its bearer token is
    /// signed by Google, for our audience, as our push service account.
    /// </summary>
    Task<bool> IsFromPubSubAsync(string? authorization, CancellationToken ct);
}

public sealed class GooglePlayGateway : IGooglePlayGateway
{
    private readonly GooglePlayOptions _options;
    private readonly ILogger<GooglePlayGateway> _logger;
    private readonly Lazy<AndroidPublisherService> _service;

    public GooglePlayGateway(IOptions<PaymentsOptions> options, ILogger<GooglePlayGateway> logger)
    {
        _options = options.Value.GooglePlay;
        _logger = logger;
        _service = new Lazy<AndroidPublisherService>(Create);
    }

    private AndroidPublisherService Create()
    {
        if (!_options.Configured)
            throw new InvalidOperationException("Google Play isn't configured: set Payments:GooglePlay:ServiceAccountKey.");
        var credential = CredentialFactory.FromJson<ServiceAccountCredential>(_options.ServiceAccountKey!)
            .ToGoogleCredential()
            .CreateScoped(AndroidPublisherService.Scope.Androidpublisher);
        return new AndroidPublisherService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "GolfProgress API",
        });
    }

    private PurchasesResource Purchases => _service.Value.Purchases;

    public async Task<PlayPurchase?> GetSubscriptionAsync(string purchaseToken, CancellationToken ct)
    {
        SubscriptionPurchaseV2 purchase;
        try
        {
            purchase = await Purchases.Subscriptionsv2.Get(_options.PackageName, purchaseToken).ExecuteAsync(ct);
        }
        catch (GoogleApiException e) when (IsUnknownToken(e))
        {
            return null;
        }

        var item = purchase.LineItems?.FirstOrDefault();
        return new PlayPurchase(
            State: purchase.SubscriptionState ?? "",
            ProductId: item?.ProductId,
            BasePlanId: item?.OfferDetails?.BasePlanId,
            ExpiryTime: item?.ExpiryTimeDateTimeOffset,
            AutoRenewing: item?.AutoRenewingPlan?.AutoRenewEnabled == true,
            Acknowledged: purchase.AcknowledgementState == "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED",
            AccountId: purchase.ExternalAccountIdentifiers?.ObfuscatedExternalAccountId,
            LinkedPurchaseToken: purchase.LinkedPurchaseToken);
    }

    public async Task AcknowledgeAsync(string productId, string purchaseToken, CancellationToken ct)
    {
        try
        {
            await Purchases.Subscriptions
                .Acknowledge(new SubscriptionPurchasesAcknowledgeRequest(), _options.PackageName, productId, purchaseToken)
                .ExecuteAsync(ct);
        }
        catch (GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.Conflict)
        {
            // Play's notification and the app's call arrive within a second of each other, and
            // both acknowledge: Play answers the second "already in the process of being
            // acknowledged". The other call is doing it. Should it fail, the purchase is still
            // unacknowledged, and the notification's retry or the app's next start sends it again.
            _logger.LogInformation("Google Play purchase is being acknowledged by another request already");
        }
    }

    public async Task CancelAsync(string productId, string purchaseToken, CancellationToken ct)
    {
        try
        {
            await Purchases.Subscriptions.Cancel(_options.PackageName, productId, purchaseToken).ExecuteAsync(ct);
        }
        catch (GoogleApiException e) when (IsUnknownToken(e))
        {
            // Gone already: what was asked for has happened.
        }
    }

    public async Task<bool> IsFromPubSubAsync(string? authorization, CancellationToken ct)
    {
        const string prefix = "Bearer ";
        if (!_options.PushConfigured || authorization is null || !authorization.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        try
        {
            // Checks Google's signature, the issuer, the expiry and the audience.
            var payload = await GoogleJsonWebSignature.ValidateAsync(authorization[prefix.Length..],
                new GoogleJsonWebSignature.ValidationSettings { Audience = [_options.PushAudience!] });
            return payload.EmailVerified
                   && string.Equals(payload.Email, _options.PushServiceAccount, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidJwtException e)
        {
            _logger.LogWarning("Refused a Google Play notification: {Reason}", e.Message);
            return false;
        }
    }

    // 410: expired long ago; 404: never existed; 400: not a token at all.
    private static bool IsUnknownToken(GoogleApiException e) =>
        e.HttpStatusCode is HttpStatusCode.Gone or HttpStatusCode.NotFound or HttpStatusCode.BadRequest;
}
