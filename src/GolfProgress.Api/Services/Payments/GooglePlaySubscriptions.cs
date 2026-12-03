using GolfProgress.Api.Configuration;
using GolfProgress.Domain.Enums;
using GolfProgress.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using DomainSubscription = GolfProgress.Domain.Entities.Subscription;

namespace GolfProgress.Api.Services.Payments;

public enum PlayPurchaseOutcome
{
    Recorded,
    NotAvailable,

    /// <summary>Play doesn't know the token, or it's not one of our subscriptions.</summary>
    Invalid,

    /// <summary>Bought for another GolfProgress account (its <c>obfuscatedAccountId</c>).</summary>
    OtherAccount,

    /// <summary>Subscribed already, on the web or with another Play purchase: left unacknowledged, so Play refunds it.</summary>
    AlreadySubscribed,
}

/// <summary>
/// Subscribing in the Android app with Google Play (#311, docs/payments.md → "API"). The app
/// sends the purchase token after buying; Play's real-time notifications say when a token
/// changed. Either way the purchase is read from Play and its row brought in step, so
/// notifications that arrive twice, late or before the app's call leave the same result.
/// </summary>
public sealed class GooglePlaySubscriptions
{
    /// <summary>The subscriptions and base plans in Play Console; the Android app uses the same ids.</summary>
    public const string PremiumProductId = "premium";
    public const string CoachingProductId = "coaching";
    public const string MonthlyBasePlan = "monthly";
    public const string YearlyBasePlan = "yearly";

    private readonly GolfProgressDbContext _db;
    private readonly IGooglePlayGateway _play;
    private readonly GooglePlayOptions _options;
    private readonly ILogger<GooglePlaySubscriptions> _logger;

    public GooglePlaySubscriptions(
        GolfProgressDbContext db,
        IGooglePlayGateway play,
        IOptions<PaymentsOptions> options,
        ILogger<GooglePlaySubscriptions> logger)
    {
        _db = db;
        _play = play;
        _options = options.Value.GooglePlay;
        _logger = logger;
    }

    public bool Available => _options.Configured;

    /// <summary>A purchase the app made for this user: checked with Play, recorded, and acknowledged.</summary>
    public async Task<PlayPurchaseOutcome> RecordAsync(Guid userId, string purchaseToken, CancellationToken ct)
    {
        if (!Available) return PlayPurchaseOutcome.NotAvailable;

        var purchase = await _play.GetSubscriptionAsync(purchaseToken, ct);
        if (purchase is null || ProductOf(purchase) is null) return PlayPurchaseOutcome.Invalid;
        // Someone else's token sent with this account's session: it isn't theirs to claim.
        if (purchase.AccountId != userId.ToString()) return PlayPurchaseOutcome.OtherAccount;

        return await ApplyAsync(userId, purchaseToken, purchase, ct);
    }

    /// <summary>
    /// After a notification: reads the purchase from Play and brings its row in step. A token
    /// not seen before is recorded for the account it was bought for, so a purchase counts
    /// even if the app never got to send it.
    /// </summary>
    public async Task SyncAsync(string purchaseToken, CancellationToken ct)
    {
        var purchase = await _play.GetSubscriptionAsync(purchaseToken, ct);
        var row = await RowAsync(purchaseToken, ct);

        if (purchase is null || ProductOf(purchase) is null)
        {
            if (row is not null)
            {
                row.Status = SubscriptionStatus.Expired;
                row.UpdatedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(ct);
            }
            return;
        }

        var userId = row?.UserId ?? await UserOfAsync(purchase, ct);
        if (userId is null)
        {
            _logger.LogWarning("Google Play purchase for {AccountId} belongs to no known user", purchase.AccountId);
            return;
        }

        var outcome = await ApplyAsync(userId.Value, purchaseToken, purchase, ct);
        if (outcome == PlayPurchaseOutcome.AlreadySubscribed)
            _logger.LogWarning("Google Play purchase for user {UserId} left unacknowledged: they're subscribed already", userId);
    }

    /// <summary>
    /// Cancels the user's Play subscriptions before their account is deleted: they stop
    /// renewing, so nobody pays for an account that's gone. Throws when Play can't be reached.
    /// </summary>
    public async Task CancelAllAsync(Guid userId, CancellationToken ct)
    {
        var rows = await _db.Subscriptions.AsNoTracking()
            .Where(s => s.UserId == userId && s.Source == SubscriptionSource.GooglePlay && s.CancelAt == null
                        && s.Status != SubscriptionStatus.Cancelled && s.Status != SubscriptionStatus.Expired)
            .ToListAsync(ct);
        if (rows.Count == 0) return;
        if (!Available)
        {
            _logger.LogWarning("Couldn't cancel the Google Play subscriptions of account {UserId}: Google Play isn't configured", userId);
            return;
        }
        foreach (var row in rows) await _play.CancelAsync(ProductIdOf(row.Product), row.ExternalId, ct);
    }

    private async Task<PlayPurchaseOutcome> ApplyAsync(
        Guid userId, string purchaseToken, PlayPurchase purchase, CancellationToken ct, bool retried = false)
    {
        var (product, period) = ProductOf(purchase)!.Value;
        var now = DateTimeOffset.UtcNow;
        var status = StatusOf(purchase, now);
        var row = await RowAsync(purchaseToken, ct);
        var inserting = row is null;

        if (row is null)
        {
            // Not paid for yet (a pending payment), or over: nothing to give.
            if (status is not (SubscriptionStatus.Active or SubscriptionStatus.InGracePeriod)) return PlayPurchaseOutcome.Recorded;
            // One subscription at a time, wherever it was bought.
            if (await SubscribedElsewhereAsync(userId, product, purchaseToken, purchase.LinkedPurchaseToken, ct))
                return PlayPurchaseOutcome.AlreadySubscribed;

            row = new DomainSubscription
            {
                SubscriptionId = Guid.NewGuid(),
                UserId = userId,
                Source = SubscriptionSource.GooglePlay,
                ExternalId = purchaseToken,
                Product = product,
                CreatedAt = now,
            };
            _db.Subscriptions.Add(row);
        }

        row.Period = period;
        Update(row, purchase, now);

        // Changing plan or resubscribing gives a new token that replaces the old one.
        if (purchase.LinkedPurchaseToken is { } linked)
        {
            foreach (var replaced in await _db.Subscriptions
                         .Where(s => s.Source == SubscriptionSource.GooglePlay && s.ExternalId == linked && s.Status != SubscriptionStatus.Expired)
                         .ToListAsync(ct))
            {
                replaced.Status = SubscriptionStatus.Expired;
                replaced.UpdatedAt = now;
            }
        }

        // Saved first: if acknowledging fails, the next notification or the app's retry does it.
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (inserting && !retried)
        {
            // Play's notification and the app's call arrive within a second of each other, and
            // the other one inserted this purchase's row first (the index on Source, ExternalId
            // and Product is unique). Read it again: this time it updates that row, with the
            // purchase as Play has it now, acknowledged by the other request perhaps. Once
            // only, so any other failure still surfaces.
            _db.ChangeTracker.Clear();
            var current = await _play.GetSubscriptionAsync(purchaseToken, ct) ?? purchase;
            return await ApplyAsync(userId, purchaseToken, current, ct, retried: true);
        }
        if (!purchase.Acknowledged && row.GivesAccess) await _play.AcknowledgeAsync(ProductIdOf(product), purchaseToken, ct);
        return PlayPurchaseOutcome.Recorded;
    }

    /// <summary>
    /// Whether another subscription already gives what this purchase would: any from Stripe,
    /// or another Play purchase of the same product. Those Play rows are read again first,
    /// in case a notification that ended them went missing.
    /// </summary>
    private async Task<bool> SubscribedElsewhereAsync(
        Guid userId, SubscriptionProduct product, string purchaseToken, string? linkedToken, CancellationToken ct)
    {
        var others = await _db.Subscriptions
            .Where(s => s.UserId == userId && s.ExternalId != purchaseToken && s.ExternalId != linkedToken
                        && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.InGracePeriod))
            .ToListAsync(ct);
        if (others.Any(s => s.Source == SubscriptionSource.Stripe)) return true;

        var now = DateTimeOffset.UtcNow;
        foreach (var other in others.Where(s => s.Source == SubscriptionSource.GooglePlay && s.Product == product))
        {
            if (await _play.GetSubscriptionAsync(other.ExternalId, ct) is { } current) Update(other, current, now);
            else other.Status = SubscriptionStatus.Expired;
            if (other.GivesAccess)
            {
                await _db.SaveChangesAsync(ct);
                return true;
            }
        }
        // Saved with the new row.
        return false;
    }

    private static void Update(DomainSubscription row, PlayPurchase purchase, DateTimeOffset now)
    {
        row.Status = StatusOf(purchase, now) ?? SubscriptionStatus.OnHold;
        row.CurrentPeriodEnd = purchase.ExpiryTime ?? now;
        row.CancelAt = purchase.AutoRenewing ? null : purchase.ExpiryTime;
        row.UpdatedAt = now;
    }

    private Task<DomainSubscription?> RowAsync(string purchaseToken, CancellationToken ct) =>
        _db.Subscriptions.FirstOrDefaultAsync(s => s.Source == SubscriptionSource.GooglePlay && s.ExternalId == purchaseToken, ct);

    private async Task<Guid?> UserOfAsync(PlayPurchase purchase, CancellationToken ct) =>
        Guid.TryParse(purchase.AccountId, out var id) && await _db.Users.AnyAsync(u => u.UserId == id, ct) ? id : null;

    internal static (SubscriptionProduct, SubscriptionPeriod)? ProductOf(PlayPurchase purchase)
    {
        SubscriptionProduct? product = purchase.ProductId switch
        {
            PremiumProductId => SubscriptionProduct.Premium,
            CoachingProductId => SubscriptionProduct.Coaching,
            _ => null,
        };
        SubscriptionPeriod? period = purchase.BasePlanId switch
        {
            MonthlyBasePlan => SubscriptionPeriod.Month,
            YearlyBasePlan => SubscriptionPeriod.Year,
            _ => null,
        };
        return product is { } p && period is { } q ? (p, q) : null;
    }

    private static string ProductIdOf(SubscriptionProduct product) =>
        product == SubscriptionProduct.Coaching ? CoachingProductId : PremiumProductId;

    /// <summary>Play's state, simplified; null while a payment is pending: nothing's paid yet.</summary>
    internal static SubscriptionStatus? StatusOf(PlayPurchase purchase, DateTimeOffset now) => purchase.State switch
    {
        "SUBSCRIPTION_STATE_ACTIVE" => SubscriptionStatus.Active,
        // Cancelled, but paid until it expires.
        "SUBSCRIPTION_STATE_CANCELED" => purchase.ExpiryTime > now ? SubscriptionStatus.Active : SubscriptionStatus.Expired,
        "SUBSCRIPTION_STATE_IN_GRACE_PERIOD" => SubscriptionStatus.InGracePeriod,
        "SUBSCRIPTION_STATE_ON_HOLD" or "SUBSCRIPTION_STATE_PAUSED" => SubscriptionStatus.OnHold,
        "SUBSCRIPTION_STATE_EXPIRED" or "SUBSCRIPTION_STATE_PENDING_PURCHASE_CANCELED" => SubscriptionStatus.Expired,
        _ => null,
    };
}
