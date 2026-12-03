using GolfProgress.Api.Configuration;
using GolfProgress.Api.Services.Payments;
using GolfProgress.Domain.Entities;
using GolfProgress.Domain.Enums;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace GolfProgress.Api.Tests;

/// <summary>
/// Issue #311: subscribing in the Android app with Google Play. The Play Developer API is a
/// fake; so is the check of Pub/Sub's signed token, which stands for Google's own code.
/// </summary>
public sealed class GooglePlaySubscriptionTests : IAsyncLifetime
{
    private const string Password = "Correct-horse-1";
    private const string PushToken = "Bearer signed-by-google";

    private readonly OtherRequestInsertsFirst _race = new();
    private readonly ApiFactory _base;
    private readonly FakePlay _play = new();
    private WebApplicationFactory<Program> _factory = null!;
    private readonly Guid _annId = Guid.NewGuid();
    private readonly Guid _bobId = Guid.NewGuid();

    public GooglePlaySubscriptionTests() => _base = new ApiFactory(_race);

    public async Task InitializeAsync()
    {
        _factory = _base.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.PostConfigure<PaymentsOptions>(o => o.GooglePlay = new GooglePlayOptions
            {
                ServiceAccountKey = "{}",
                PushAudience = "https://api.example.test/webhooks/google-play",
                PushServiceAccount = "pubsub@example.iam.gserviceaccount.com",
            });
            s.AddSingleton<IGooglePlayGateway>(_play);
        }));

        await _base.WithDbAsync(async db =>
        {
            var ann = TestWorld.NewUser(_annId, "ann@example.test");
            using var scope = _base.Services.CreateScope();
            ann.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>().HashPassword(ann, Password);
            db.Users.AddRange(ann, TestWorld.NewUser(_bobId, "bob@example.test"));
            await db.SaveChangesAsync();
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        _base.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task APurchase_IsRecordedAndAcknowledged_AndMeShowsIt()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "yearly", _annId);

        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync("tok_premium")).StatusCode);

        var me = await Ann().GetFromJsonAsync<JsonElement>("/me");
        Assert.Equal("Subscribed", me.GetProperty("plan").GetString());
        var subscription = me.GetProperty("subscription");
        Assert.Equal("GooglePlay", subscription.GetProperty("source").GetString());
        Assert.Equal("Year", subscription.GetProperty("period").GetString());
        Assert.False(subscription.GetProperty("coachingAddOn").GetBoolean());
        Assert.Equal([("premium", "tok_premium")], _play.Acknowledged);

        // Sent again, as the app does until it sees it acknowledged: nothing changes.
        _play.Purchases["tok_premium"] = _play.Purchases["tok_premium"] with { Acknowledged = true };
        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync("tok_premium")).StatusCode);
        Assert.Single(_play.Acknowledged);
        await _base.WithDbAsync(async db => Assert.Equal(1, await db.Subscriptions.CountAsync()));
    }

    [Fact]
    public async Task WhenTheNotificationRecordsThePurchaseFirst_TheAppsCallStillSucceeds()
    {
        // Seen on staging: the notification and the app's call arrive within a second, and
        // the other one inserts the row between this one's read and its save.
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);
        _race.Before = () => _base.WithDbAsync(async db =>
        {
            db.Subscriptions.Add(Row(_annId, SubscriptionSource.GooglePlay, "tok_premium", SubscriptionProduct.Premium));
            await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync("tok_premium")).StatusCode);

        Assert.True(_race.Raced);
        await _base.WithDbAsync(async db => Assert.Equal(1, await db.Subscriptions.CountAsync()));
        Assert.Equal([("premium", "tok_premium")], _play.Acknowledged);
        var me = await Ann().GetFromJsonAsync<JsonElement>("/me");
        Assert.Equal("Subscribed", me.GetProperty("plan").GetString());
    }

    [Fact]
    public async Task Coaching_IsItsOwnPurchase_AddedToTheSubscription()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);
        _play.Purchases["tok_coaching"] = Purchase("coaching", "monthly", _annId);

        await RecordAsync("tok_premium");
        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync("tok_coaching")).StatusCode);

        var me = await Ann().GetFromJsonAsync<JsonElement>("/me");
        Assert.True(me.GetProperty("coaching").GetBoolean());
        Assert.True(me.GetProperty("subscription").GetProperty("coachingAddOn").GetBoolean());
    }

    [Fact]
    public async Task AnUnknownToken_OrAnotherAccountsPurchase_IsRefused()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await RecordAsync("tok_nothing")).StatusCode);

        _play.Purchases["tok_bob"] = Purchase("premium", "monthly", _bobId);
        var response = await RecordAsync("tok_bob");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("/purchase-of-another-account", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());

        _play.Purchases["tok_other_app"] = Purchase("gold", "monthly", _annId);
        Assert.Equal(HttpStatusCode.BadRequest, (await RecordAsync("tok_other_app")).StatusCode);

        await _base.WithDbAsync(async db => Assert.False(await db.Subscriptions.AnyAsync()));
        Assert.Empty(_play.Acknowledged);
    }

    [Fact]
    public async Task SomeoneSubscribedOnTheWeb_IsRefused_AndLeftUnacknowledgedSoPlayRefundsIt()
    {
        await _base.WithDbAsync(async db =>
        {
            db.Subscriptions.Add(Row(_annId, SubscriptionSource.Stripe, "sub_1", SubscriptionProduct.Premium));
            await db.SaveChangesAsync();
        });
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);

        var response = await RecordAsync("tok_premium");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.EndsWith("/already-subscribed", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("type").GetString());
        Assert.Empty(_play.Acknowledged);
    }

    [Fact]
    public async Task ASecondPlayPurchase_OfTheSameProduct_IsRefused_UnlessTheFirstHasEnded()
    {
        _play.Purchases["tok_1"] = Purchase("premium", "monthly", _annId);
        await RecordAsync("tok_1");
        _play.Purchases["tok_2"] = Purchase("premium", "monthly", _annId);

        Assert.Equal(HttpStatusCode.Conflict, (await RecordAsync("tok_2")).StatusCode);

        // The first expired without its notification arriving: read again, it no longer counts.
        _play.Purchases["tok_1"] = _play.Purchases["tok_1"] with { State = "SUBSCRIPTION_STATE_EXPIRED" };
        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync("tok_2")).StatusCode);
    }

    [Fact]
    public async Task ChangingPlan_ReplacesTheLinkedPurchase()
    {
        _play.Purchases["tok_monthly"] = Purchase("premium", "monthly", _annId);
        await RecordAsync("tok_monthly");
        _play.Purchases["tok_yearly"] = Purchase("premium", "yearly", _annId) with { LinkedPurchaseToken = "tok_monthly" };

        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync("tok_yearly")).StatusCode);

        await _base.WithDbAsync(async db =>
        {
            Assert.Equal(SubscriptionStatus.Expired, (await db.Subscriptions.SingleAsync(s => s.ExternalId == "tok_monthly")).Status);
            Assert.Equal(SubscriptionPeriod.Year, (await db.Subscriptions.SingleAsync(s => s.ExternalId == "tok_yearly")).Period);
        });
    }

    [Fact]
    public async Task APendingPayment_GivesNothingYet()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId) with { State = "SUBSCRIPTION_STATE_PENDING" };

        Assert.Equal(HttpStatusCode.NoContent, (await RecordAsync("tok_premium")).StatusCode);

        Assert.Equal(JsonValueKind.Null, (await Ann().GetFromJsonAsync<JsonElement>("/me")).GetProperty("subscription").ValueKind);
        Assert.Empty(_play.Acknowledged);
    }

    [Fact]
    public async Task ANotification_RecordsAPurchaseTheAppNeverSent_ForTheAccountItWasBoughtFor()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);

        Assert.Equal(HttpStatusCode.OK, (await NotifyAsync(4, "tok_premium")).StatusCode);

        await _base.WithDbAsync(async db => Assert.Equal(_annId, (await db.Subscriptions.SingleAsync()).UserId));
        Assert.Single(_play.Acknowledged);
    }

    [Fact]
    public async Task Notifications_FollowCancellingGracePeriodsAndExpiry()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);
        await RecordAsync("tok_premium");

        // Cancelled: paid until the period ends, and it won't renew.
        _play.Purchases["tok_premium"] = _play.Purchases["tok_premium"] with { State = "SUBSCRIPTION_STATE_CANCELED", AutoRenewing = false };
        await NotifyAsync(3, "tok_premium");
        var subscription = (await Ann().GetFromJsonAsync<JsonElement>("/me")).GetProperty("subscription");
        Assert.Equal(JsonValueKind.Null, subscription.GetProperty("renewsAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, subscription.GetProperty("cancelsAt").ValueKind);

        _play.Purchases["tok_premium"] = _play.Purchases["tok_premium"] with { State = "SUBSCRIPTION_STATE_IN_GRACE_PERIOD", AutoRenewing = true };
        await NotifyAsync(6, "tok_premium");
        Assert.Equal("Subscribed", (await Ann().GetFromJsonAsync<JsonElement>("/me")).GetProperty("plan").GetString());

        _play.Purchases["tok_premium"] = _play.Purchases["tok_premium"] with { State = "SUBSCRIPTION_STATE_EXPIRED" };
        await NotifyAsync(13, "tok_premium");
        Assert.Equal(JsonValueKind.Null, (await Ann().GetFromJsonAsync<JsonElement>("/me")).GetProperty("subscription").ValueKind);
    }

    [Fact]
    public async Task ARefund_EndsTheSubscription()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);
        await RecordAsync("tok_premium");
        _play.Purchases.Remove("tok_premium");

        var voided = """{"version":"1.0","packageName":"com.golfprogress.app","voidedPurchaseNotification":{"purchaseToken":"tok_premium","orderId":"GPA.1","productType":1,"refundType":1}}""";
        Assert.Equal(HttpStatusCode.OK, (await PushAsync(voided)).StatusCode);

        await _base.WithDbAsync(async db => Assert.Equal(SubscriptionStatus.Expired, (await db.Subscriptions.SingleAsync()).Status));
    }

    [Fact]
    public async Task AnUnsignedPush_Is401_AndAnUnreadableOrForeignOne_IsIgnored()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);

        Assert.Equal(HttpStatusCode.Unauthorized, (await NotifyAsync(4, "tok_premium", authorization: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await NotifyAsync(4, "tok_premium", authorization: "Bearer forged")).StatusCode);
        // Answered 200, so Pub/Sub doesn't keep sending them.
        Assert.Equal(HttpStatusCode.OK, (await PushAsync("not json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PushAsync(
            """{"packageName":"com.example.other","subscriptionNotification":{"notificationType":4,"purchaseToken":"tok_premium","subscriptionId":"premium"}}""")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PushAsync("""{"packageName":"com.golfprogress.app","testNotification":{"version":"1.0"}}""")).StatusCode);

        await _base.WithDbAsync(async db => Assert.False(await db.Subscriptions.AnyAsync()));
    }

    [Fact]
    public async Task UntilItsSetUp_BothAre503()
    {
        var unconfigured = _base.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<IGooglePlayGateway>(_play)));
        var client = unconfigured.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestWorld.TokenFor(_annId));

        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await client.PostAsJsonAsync("/me/subscription/google-play", new { purchaseToken = "tok" })).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable,
            (await unconfigured.CreateClient().PostAsync("/webhooks/google-play", new StringContent("{}"))).StatusCode);
    }

    [Fact]
    public async Task DeletingTheAccount_CancelsThePlaySubscriptions_OrDeletesNothingIfItCant()
    {
        _play.Purchases["tok_premium"] = Purchase("premium", "monthly", _annId);
        _play.Purchases["tok_coaching"] = Purchase("coaching", "monthly", _annId);
        await RecordAsync("tok_premium");
        await RecordAsync("tok_coaching");

        _play.CancelFails = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await DeleteAnnAsync()).StatusCode);
        await _base.WithDbAsync(async db => Assert.True(await db.Users.AnyAsync(u => u.UserId == _annId)));

        _play.CancelFails = false;
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAnnAsync()).StatusCode);
        Assert.Equal(["coaching:tok_coaching", "premium:tok_premium"], _play.Cancelled.Order());
    }

    private Task<HttpResponseMessage> RecordAsync(string token) =>
        Ann().PostAsJsonAsync("/me/subscription/google-play", new { purchaseToken = token });

    private Task<HttpResponseMessage> DeleteAnnAsync() =>
        Ann().SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/me") { Content = JsonContent.Create(new { password = Password }) });

    private Task<HttpResponseMessage> NotifyAsync(int type, string token, string? authorization = PushToken) =>
        PushAsync("{\"version\":\"1.0\",\"packageName\":\"com.golfprogress.app\",\"eventTimeMillis\":\"1700000000000\","
                  + "\"subscriptionNotification\":{\"version\":\"1.0\",\"notificationType\":" + type
                  + ",\"purchaseToken\":\"" + token + "\",\"subscriptionId\":\"premium\"}}", authorization);

    /// <summary>Posts a notification as Pub/Sub pushes it: base64 in message.data.</summary>
    private async Task<HttpResponseMessage> PushAsync(string notification, string? authorization = PushToken)
    {
        var body = JsonSerializer.Serialize(new
        {
            message = new { data = Convert.ToBase64String(Encoding.UTF8.GetBytes(notification)), messageId = "1" },
            subscription = "projects/golfprogress/subscriptions/play-notifications",
        });
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/google-play") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return await _factory.CreateClient().SendAsync(request);
    }

    private HttpClient Ann()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", TestWorld.TokenFor(_annId));
        return client;
    }

    private static PlayPurchase Purchase(string product, string basePlan, Guid account) => new(
        State: "SUBSCRIPTION_STATE_ACTIVE",
        ProductId: product,
        BasePlanId: basePlan,
        ExpiryTime: DateTimeOffset.UtcNow.AddDays(30),
        AutoRenewing: true,
        Acknowledged: false,
        AccountId: account.ToString(),
        LinkedPurchaseToken: null);

    private static Subscription Row(Guid userId, SubscriptionSource source, string externalId, SubscriptionProduct product) => new()
    {
        SubscriptionId = Guid.NewGuid(),
        UserId = userId,
        Source = source,
        ExternalId = externalId,
        Product = product,
        Period = SubscriptionPeriod.Month,
        Status = SubscriptionStatus.Active,
        CurrentPeriodEnd = DateTimeOffset.UtcNow.AddDays(30),
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    /// <summary>
    /// Another request recording the same purchase at the same moment: the first time a new
    /// subscription row is saved, it inserts the row itself (<see cref="Before"/>), and the
    /// save then fails as the unique index on Source, ExternalId and Product makes it fail
    /// on SQL Server (the in-memory database has no unique indexes).
    /// </summary>
    private sealed class OtherRequestInsertsFirst : SaveChangesInterceptor
    {
        public Func<Task>? Before { get; set; }
        public bool Raced { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (Before is { } before && eventData.Context!.ChangeTracker.Entries<Subscription>().Any(e => e.State == EntityState.Added))
            {
                Before = null;
                await before();
                Raced = true;
                throw new DbUpdateException("Cannot insert duplicate key row in object 'dbo.Subscriptions'.");
            }
            return await base.SavingChangesAsync(eventData, result, ct);
        }
    }

    /// <summary>The Play Developer API in memory.</summary>
    private sealed class FakePlay : IGooglePlayGateway
    {
        public Dictionary<string, PlayPurchase> Purchases { get; } = [];
        public List<(string Product, string Token)> Acknowledged { get; } = [];
        public List<string> Cancelled { get; } = [];
        public bool CancelFails { get; set; }

        public Task<PlayPurchase?> GetSubscriptionAsync(string purchaseToken, CancellationToken ct) =>
            Task.FromResult(Purchases.GetValueOrDefault(purchaseToken));

        public Task AcknowledgeAsync(string productId, string purchaseToken, CancellationToken ct)
        {
            Acknowledged.Add((productId, purchaseToken));
            Purchases[purchaseToken] = Purchases[purchaseToken] with { Acknowledged = true };
            return Task.CompletedTask;
        }

        public Task CancelAsync(string productId, string purchaseToken, CancellationToken ct)
        {
            if (CancelFails) throw new Google.GoogleApiException("androidpublisher", "Play is down");
            Cancelled.Add($"{productId}:{purchaseToken}");
            return Task.CompletedTask;
        }

        public Task<bool> IsFromPubSubAsync(string? authorization, CancellationToken ct) =>
            Task.FromResult(authorization == PushToken);
    }
}
