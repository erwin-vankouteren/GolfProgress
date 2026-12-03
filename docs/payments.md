# Subscriptions and payments

How GolfProgress is paid for, on the web and Android; iOS follows later (M2 iOS onwards).
Settles #303 ("how coaching is priced"). The work: milestone M7 Payments (#308). Live in
production since 4 December 2026; for users it's explained in [`guide/subscription.md`](guide/subscription.md).

## Decisions

| | |
|---|---|
| **Free trial** | Everything, coaching included, for the first **30 days** after signing up. No card needed. |
| **Subscription** | **€2.99 a month** or **€29 a year**: logging rounds, reflections, practice and monthly reviews. |
| **Coaching** | An add-on for **golfers**: **€1.99 a month** or **€19 a year**, on top of the subscription. A coach's side is free. |
| **After the trial, unsubscribed** | **Read-only**: sign in, see everything, change the profile, export, delete the account, subscribe. Nothing new can be logged. |
| **Web payments** | **Stripe** (Checkout and the Customer Portal). We're the seller, so we handle the VAT. |
| **Android payments** | **Google Play Billing**, as Play requires for a subscription sold in the app. |
| **Source of truth** | The API. A subscription bought on the web counts on Android, and the other way round. |

Prices include VAT. They live in Stripe and Play Console, not in code; the API only knows
which product is which.

### Why the golfer pays for coaching

Coaching is something a golfer brings their coach into, so the golfer pays and the coach
never has a reason to say no. A coach with many students isn't charged for each of them.
Coaches who also log their own golf need a subscription for that, like anyone else.

### Read-only, not locked

The terms promise that users keep access to what they've entered (terms → "Price"). An
account whose trial ended keeps every screen for reading, so nothing is held hostage, and
logging a round is one subscription away.

### One trial, from the server

The trial is the API's, counted from the account's creation, not a trial offer in Stripe
or Play: it needs no card, it's the same on every platform, and it can't be restarted by
subscribing on another one. The stores' own free-trial offers stay off.

## What each state allows

| | Trial | Subscribed | Subscribed + Coaching | Read-only |
|---|---|---|---|---|
| See rounds, practice, progress, reviews | ✓ | ✓ | ✓ | ✓ |
| Log, edit and delete rounds, reflections, practice; generate a review | ✓ | ✓ | ✓ | — |
| Profile, preferences, password, export, delete account | ✓ | ✓ | ✓ | ✓ |
| Invite coaches; coaches see their data; write feedback; goals | ✓ | — | ✓ | — |

**When Coaching stops** (the add-on lapses, or the golfer drops to read-only), the links
stay but are **paused**: the coach's routes answer 404 as if the link had ended, and the
coach's Students list shows the golfer as paused, without their last activity or unread
replies; the weekly digest leaves them out. The coach can still end a paused link.
Renewing resumes them, with nothing lost. Feedback and goals already written stay
visible to the golfer, but they can't invite a coach or write to one: those answer 402
with problem type `coaching-required`.

**A coach's own state doesn't matter** for coaching: a coach who never subscribed can
still read their students' data, write feedback and set goals, as long as the golfer has
Coaching.

## Existing accounts

Accounts created before payments launch get a trial that ends **30 days after launch**, or
30 days after they signed up if that's later, so the terms' "30 days' notice" holds. From
launch, the app shows a banner saying when their free period ends and what it costs.

## API

**State on GET /me** (new fields):

| Field | Meaning |
|---|---|
| `plan` | `Trial`, `Subscribed` or `ReadOnly` |
| `trialEndsAt` | When the trial ends (also shown once it has) |
| `coaching` | Whether Coaching is on: in the trial, or as an add-on |
| `subscription` | Null, or `{ source: Stripe \| GooglePlay, period: Month \| Year, renewsAt, cancelsAt, coachingAddOn }` |

**Enforcement:** one filter decides every write: in read-only, the endpoints that log or
change rounds, reflections, practice sessions and reviews answer **402** with problem type
`subscription-required`. Coaching checks join `CoachAccess` (docs/coach-access.md → "API"):
a link whose golfer doesn't have Coaching counts as not active. The clients show the reason
and a Subscribe button; they also hide the actions in read-only, so the 402 is a backstop.

**Stripe (web):**

| Endpoint | Purpose |
|---|---|
| `POST /me/subscription/checkout` | A Stripe Checkout session for `{ period, coaching }`; the web app redirects to its URL |
| `POST /me/subscription/portal` | A Customer Portal session: change period, add or remove Coaching, cancel, invoices |
| `POST /webhooks/stripe` | `checkout.session.completed`, `customer.subscription.*`, `invoice.payment_failed`; checked against the signing secret |

**Google Play (Android):**

| Endpoint | Purpose |
|---|---|
| `POST /me/subscription/google-play` | The app sends a purchase token after buying; the API checks it with the Play Developer API (`purchases.subscriptionsv2`), records it and acknowledges it. 204; 400 for a token Play doesn't know; 409 `already-subscribed` or `purchase-of-another-account` |
| `POST /webhooks/google-play` | Real-time developer notifications, pushed by a Pub/Sub subscription: renewals, cancellations, holds, refunds. Each push carries a token Google signs for the push subscription's audience and service account; anything else is a 401 |

Products in Play Console: subscription `premium` (base plans `monthly`, `yearly`) and
subscription `coaching` (base plans `monthly`, `yearly`). They're two purchases, each with
its own token: the app sells the subscription first, and then Coaching for the same period.
The app passes the user's id as `obfuscatedAccountId`, so a notification can be matched
to an account, and so nobody can claim another account's token.

**Every change is read from Play.** A notification only says which token changed; the API
then reads it, so notifications that arrive twice, late, or before the app's call give the
same result. A token the API hasn't seen yet is recorded from its notification too, for the
account it was bought for: a purchase counts even if the app stopped before sending it.
On every start the app also sends any purchase Play hasn't had acknowledged.

**Acknowledging, and refunds by not doing so:** Play refunds a purchase that isn't
acknowledged within three days. The API acknowledges once it has recorded the purchase,
and leaves it unacknowledged when it refuses it (subscribed already), so Play refunds it.

**Changing plan:** switching period in Play gives a new token that names the old one
(`linkedPurchaseToken`); the old row ends.

**One subscription at a time:** someone subscribed in one place sees "Managed in Google
Play" or "Managed on the web" in the other, and can't buy a second. The Android app
doesn't link to the web at all: it only says the subscription was bought on the website,
as Play's payments policy doesn't allow pointing to other ways to pay.

## Data model

| Table | Columns |
|---|---|
| `Subscriptions` | Id, UserId, Source (Stripe, GooglePlay), ExternalId (Stripe subscription id, or Play purchase token), Product (Premium, Coaching), Period, Status (Active, InGracePeriod, OnHold, Cancelled, Expired), CurrentPeriodEnd, CancelAt, CreatedAt, UpdatedAt |
| `Users` | Gains `StripeCustomerId` (with Stripe, #310) |

A user is **Subscribed** while a Premium row is Active or InGracePeriod, and has the
add-on while a Coaching row is. Webhooks only update rows; the state is derived on read.

The trial isn't stored either: it ends `Payments:TrialDays` (30) after the account was
created, or after `Payments:LaunchDate`, whichever is later. Until `LaunchDate` is set,
everyone is in the launch period: `plan` is `Trial` and `trialEndsAt` is null.

## Privacy, tax and legal

- **Payment details** never reach us: Stripe and Google take them. We keep the customer and
  subscription ids, status and dates. Account deletion cancels the subscription and deletes
  the rows: a Stripe one ends at once, a Play one stops renewing and lasts to the end of
  its period. If either can't be reached, nothing is deleted.
- **VAT:** as the seller on the web, we charge Dutch VAT, or the customer's country's
  through the EU One-Stop Shop. The prices are what customers pay, VAT included, and the VAT
  is accounted for outside Stripe (Stripe Tax is off: `stripeAutomaticTax`); registering
  for OSS is yours to do. On Google Play, Google is the seller and handles VAT.
- **Right of withdrawal (EU):** 14 days, unless the customer agrees to start straight away
  and gives up that right. Checkout asks for that consent.
- **Documents to update before launch:** terms → "Price" (plans, renewal, cancelling,
  withdrawal), privacy policy (Stripe as processor, what we keep), store declarations
  (Financial info → Purchase history), Play listing (in-app purchases: yes).

## Setup outside the code (yours)

1. **Stripe**, in test mode for staging and live mode for production:
   - Products **GolfProgress** (€2.99 a month, €29 a year) and **Coaching** (€1.99, €19),
     the amounts customers pay (set up with tax behaviour "exclusive", so Stripe adds
     nothing to them). Their four `price_…` ids go into `stripePrices` in
     `infra/<environment>.bicepparam`.
   - **Customer Portal** set up (switching period, adding and removing
     Coaching, cancelling, invoices), and the terms' URL `https://<web>/terms` under
     Settings → Public details: checkout asks to accept it.
   - A **webhook** to `https://<api>/webhooks/stripe` for `checkout.session.completed` and
     `customer.subscription.created`, `.updated` and `.deleted`.
   - Into the environment's Key Vault, **before** setting `stripePrices`: the secret key as
     `stripe-secret-key`, the webhook's signing secret as `stripe-webhook-secret`.
2. **Google Play.** Play has no test mode: staging and production check purchases of the
   same app, and license testers buy without paying.
   - A **payments profile** linked to the developer account (Play Console → Setup →
     Payments profile), and a build with the Billing Library on a testing track: Play
     Console only lets you create subscriptions after that.
   - Subscriptions **`premium`** (base plans `monthly` €2.99 and `yearly` €29) and
     **`coaching`** (`monthly` €1.99, `yearly` €19), auto-renewing, with no offers (the
     trial is the API's).
   - A Google Cloud **service account for the API**, separate from the release one, so the
     API's key can't publish the app. In Play Console → Users and permissions it gets "View
     financial data" and "Manage orders and subscriptions" for the app. Its JSON key goes
     into the environment's Key Vault as `google-play-service-account`.
   - A **Pub/Sub topic** that Play publishes to (grant
     `google-play-developer-notifications@system.gserviceaccount.com` "Pub/Sub Publisher"
     on it), named in Play Console → Monetization setup → Real-time developer notifications.
     A **push subscription** on it to `https://<api>/webhooks/google-play` with
     authentication on: a service account to sign as, and the endpoint URL as audience.
     Production and staging each get their own push subscription on the same topic.
   - `googlePlay` in `infra/<environment>.bicepparam`: `{ pushAudience, pushServiceAccount }`,
     the push subscription's audience and service account. Set it only after the key is in
     Key Vault: the settings refer to it.

   As set up on 2026-12-03, in the Google Cloud project `golfprogress-release` (the release
   uploads' project): service accounts `golfprogress-api-play` (the API's, with a key) and
   `play-push` (signs the pushes, no key); topic `play-notifications`; push subscriptions
   `play-push-staging` and `play-push-production`. Subscriptions `premium` and `coaching`
   in Play Console, with the Netherlands' prices set including VAT: a price entered for
   all countries is taken as before VAT, and Play adds each country's VAT to it.
3. **OSS VAT registration** with the Belastingdienst, before the first EU sale outside the
   Netherlands.

## Phasing

1. **Plans and read-only** (API, web, Android): the trial, `plan` on `/me`, read-only
   enforcement and screens, the banner for existing accounts. Shippable on its own:
   nobody pays yet, and the trial covers everyone.
2. **Stripe on the web.**
3. **Google Play Billing on Android.**
4. **Coaching as an add-on:** pausing links, the add-on in both checkouts.
5. **Legal and listings**, then **launch**: setting `Payments__LaunchDate` on the API's App Service, the date that starts the existing accounts'
   30 days. Production launched on 2026-12-04 (`paymentsLaunchDate` in
   infra/production.bicepparam), before any account existed, so every trial runs 30 days
   from sign-up.

## Open questions

- **Juniors** (M6): whether a parent pays, and how that fits the add-on.
