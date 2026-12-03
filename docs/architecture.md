# GolfProgress architecture

GolfProgress helps golfers see progress beyond their score: every round gets a fitness
score built from four pillars (Execution, Damage control, Consistency, Habits), plus
micro-wins, a recommended next focus ("next lever"), and monthly reviews.

This document describes the full system: the API plus three clients, a **web app**, an
**iOS app** and an **Android app**, and the decisions behind it. As of December 2026 the
API, the web app ([golfprogress.app](https://golfprogress.app)) and the Android app (Google
Play) are live, with coaching and subscriptions; the iOS app is paused (see
[Delivery phases](#delivery-phases)). Coaching is in [`coach-access.md`](coach-access.md),
subscriptions in [`payments.md`](payments.md). The screens and navigation are in
[`clients/ux-design.md`](clients/ux-design.md). Deployment configuration is in
[`deployment.md`](deployment.md), and the database model in [`../db/README.md`](../db/README.md).

## System overview

```mermaid
flowchart LR
    subgraph Clients
        web["Web app<br/>React + TypeScript"]
        ios["iOS app<br/>Swift + SwiftUI"]
        android["Android app<br/>Kotlin + Jetpack Compose"]
    end

    spec[("OpenAPI spec<br/>api/openapi.json")]

    subgraph Azure
        api["GolfProgress API<br/>ASP.NET Core 8"]
        sql[("Azure SQL")]
        kv["Key Vault"]
    end

    web -- "HTTPS + JWT" --> api
    ios -- "HTTPS + JWT" --> api
    android -- "HTTPS + JWT" --> api
    api --> sql
    api -. "secrets" .-> kv
    api -- "generated at build" --> spec
    spec -- "generates API client" --> web
    spec -- "generates API client" --> ios
    spec -- "generates API client" --> android
```

- **One API, three clients.** All business logic (scoring, baselines, micro-wins,
  recommendations) stays in the API. Clients display data and collect input; they never
  compute scores themselves, so all three always agree.
- **The OpenAPI spec is the contract.** The API generates `api/openapi.json` at build
  time, and each client generates its API client from it. The spec is committed, so a
  pull request that changes the API shows exactly how the contract changed.
- **Online-only in v1.** Clients need a connection. Offline round entry is planned as a
  later feature (see [Later](#later-offline-support)); the v1 design keeps it possible.

## Decisions

| Decision | Choice | Why |
|---|---|---|
| Client technology | Native: Swift/SwiftUI (iOS), Kotlin/Jetpack Compose (Android), React + TypeScript (web) | Best platform look, feel and performance, and full access to platform features (Keychain, widgets, health data later). The cost is three UI codebases, which the shared contract and design system keep consistent |
| Repository | Monorepo: API and clients in this repository | One pull request can change the API and its clients together; one issue tracker; no package publishing for shared files |
| Shared code | The OpenAPI spec and the design tokens, not code | The three platforms share no language. Generating clients from one spec removes hand-written API models, the main source of drift |
| Offline | Not in v1 | Keeps the first release small. Every write goes straight to the API |
| Contract changes | Additive only, plus a minimum-version check | Installed mobile apps can't be force-updated, so the API can't break old clients. See [API evolution](#api-evolution) |

## Repository layout

```
/
├── src/                     API (existing): GolfProgress.Api, .Domain, .Infrastructure
├── tests/                   API tests (existing)
├── api/
│   └── openapi.json         Generated API contract, committed
├── clients/
│   ├── web/                 React + TypeScript + Vite
│   ├── ios/                 Xcode project, Swift Package for the API client
│   └── android/             Gradle project
├── design/
│   └── tokens.json          Colours, typography, spacing: one source for all clients
├── db/                      Database scripts and README (existing)
└── docs/                    This documentation
```

CI runs only what a change affects, so a web-only change doesn't trigger an iOS build
(macOS runners cost 10x Linux minutes). `.github/workflows/ci.yml` is the single entry
point: it detects the changed areas (`.github/scripts/changed-areas.sh`), calls each
affected area's workflow, and ends with a **CI result** check that always reports.
That check is the one to require before merging (#59).

| Workflow | Runs on changes to | Runner |
|---|---|---|
| API (`api.yml`) | `src/`, `tests/`, `api/`, the .NET tool and SDK pins | ubuntu |
| Web (`web.yml`) | `clients/web/`, `api/openapi.json`, `design/` | ubuntu |
| Android (`android.yml`) | `clients/android/`, `api/openapi.json`, `design/` | ubuntu |
| Design (`design.yml`) | `design/` and the generated token files: contrast and drift check | ubuntu |
| Docs (`docs.yml`) | `docs/`: builds the documentation site and the public user guide, failing on broken links between pages | ubuntu |

Changing the CI setup itself, or `.gitattributes`, runs every area. Changes outside
these areas, such as `infra/` or the root README, run none, and still get a passing
**CI result**.

## Documentation site

`docs/` is a [VitePress](https://vitepress.dev) site (`docs/package.json`):

- **Locally**, `npm run dev` serves everything: the technical documentation (these pages),
  the user guide, and the marketing plan. Links to code elsewhere in the repository open
  on GitHub. Not deployed.
- **The user guide**, `docs/guide/` in English and `docs/guide/nl/` in Dutch, is also a
  site of its own (`docs/guide/.vitepress/config.mts`). The web deploy builds it into the
  web app's output, so it's served at [golfprogress.app/help](https://golfprogress.app/help),
  open to everyone. The web app links to it from Welcome and Profile → About.
- **Its videos** are recorded from the web app by a script; see `docs/guide/media/README.md`.
- When a feature changes what users see, update the guide in both languages in the same
  pull request.

The iOS client's workflow (`ios.yml`, on macOS) is not part of CI while nobody works on
iOS: macOS runners bill 10x Linux minutes and can wait a long time for a machine. Run it
by hand from the Actions tab before picking iOS up again; its check that the iOS
package's copy of `api/openapi.json` matches will show what drifted meanwhile.

## The API contract

### Generating the spec

The API already uses Swashbuckle, but only serves Swagger UI in Development. The spec
becomes a build output instead:

1. The API build writes `api/openapi.json` (Swashbuckle CLI, or
   `Microsoft.Extensions.ApiDescription.Server`).
2. CI regenerates it and **fails if the committed file differs**, so the spec can't drift
   from the code.
3. Endpoints declare their response types and status codes
   (`[ProducesResponseType]`), errors as `ProblemDetails`, the bearer-token scheme, and
   response headers such as `X-Total-Count`. Without these the generated clients are
   untyped.

### Generated clients

| Client | Generator | Runtime |
|---|---|---|
| Web | `openapi-typescript` (types) + `openapi-fetch` | `fetch` |
| iOS | Apple's `swift-openapi-generator` (Swift Package plugin) | `URLSession` transport |
| Android | OpenAPI Generator, `kotlin` generator with `jvm-retrofit2` + `kotlinx_serialization` | Retrofit + OkHttp |

Generated code isn't edited by hand. Each client wraps it in a small repository layer of
its own, which is where token refresh, error mapping and paging live.

### API evolution

Mobile users don't all update, so several app versions are live at once:

- **Additive changes only:** new endpoints and new optional fields. Removing or renaming
  fields, or changing their meaning, isn't allowed.
- **New values in response enums** depend on whether the field is open or closed (#134).
  The generated iOS and Android clients turn a closed enum into a closed type, and fail
  to read a whole response containing a value they don't know.
  - **Open** fields may gain values at any time: `PracticeSessionResponse.sessionType`,
    `MicroWinResponse.category` and `RoundResponse.source`. The spec publishes them as
    plain strings, with the current values in `x-known-values`. Each client maps them to
    its own type with an "unknown" fallback, which the UI shows as something generic.
  - **Closed** fields are everything else (`units`, `trackingMode`, `confidenceLevel`,
    micro-win `direction`, ...): stable sets, typed directly. Adding a value to one is a
    breaking change. Raise the minimum app versions first, or add a new field.
  - **Request** enums stay closed: an app only sends values it knows.
- **Breaking change needed?** Add a new endpoint next to the old one, and remove the old
  one only once no supported app version uses it.
- **Minimum version:** `GET /client-config` returns the minimum supported version per
  platform. Apps below it show an "update required" screen instead of failing in
  unpredictable ways.

## API changes the clients need

The current API was built for a single trusted client. Before the clients can ship, it
needs:

| Change | Why |
|---|---|
| Score a round when it's logged | Today a client must call `POST /me/rounds`, then `compute`, `micro-wins/generate` and `next-lever`: four round-trips, which every client would have to orchestrate. Logging a round should do this in one request |
| `PUT` / `DELETE /rounds/{id}` | Users mistype scores. Editing must recompute the score and baseline |
| `PATCH /me` | Display name, units, tracking mode, goal focus, handicap |
| `POST /me/password` | Change password; revokes other sessions' refresh tokens |
| Password reset by email | Users forget passwords. Needs an email provider (new infrastructure) |
| `DELETE /me` | **Required by the App Store and Google Play:** apps that create accounts must let users delete them in-app |
| Refresh-token cookie for web | Browsers shouldn't keep a long-lived refresh token where JavaScript can read it (see [Authentication](#authentication)) |
| `GET /client-config` | Minimum supported app versions |
| Review per-IP rate limits | Mobile carriers put many users behind one IP (carrier-grade NAT); 10 auth requests per minute per IP may block real users |

## When scores are computed

A round's fitness score reads two windows of the user's other rounds: the **scoring
baseline**, the 5 rounds played before it (`Progress:BaselineWindowRounds`), and
**Habits**, the rounds and practice sessions in the 28 days up to it. The **current
baseline** (`GET /me/baseline`) is the user's 5 most recent rounds.

| Change | Rescored, in the same save as the change |
|---|---|
| Log a round (`POST /me/rounds`, #80) | The round, its micro-wins and the current baseline |
| Edit a round (`PUT /rounds/{id}`, #81) | The round and its micro-wins; every round whose windows held it on its old or new date; the current baseline |
| Delete a round (`DELETE /rounds/{id}`, #81) | Every round whose windows held it; the current baseline, removed if no rounds are left |

"Whose windows held it" means, for a round on day *d*: the rounds played from *d* to
*d* + 27 days, and the first 5 rounds after *d* (with any tied on the day of the fifth).
Any later round has 5 rounds newer than *d* in its scoring window, so its score can't
change, and an edit to an old round rescores a handful of rounds rather than all since.
Tests check the result equals scoring every round from scratch.

Micro-wins are a snapshot of the moment they were generated, so only the edited round's
are regenerated. `POST /rounds/{id}/compute` and `/micro-wins/generate` still recompute one
round on request.

## Choosing the next focus

"Your next focus" (`/rounds/{id}/next-lever`, and on the dashboard) picks one of three
stats from the round: penalties, three-putts or blow-up holes, each per 18 holes and
compared with the current baseline. It takes the first that applies (#292, #299):

| # | When | Focus | Reason shown |
|---|---|---|---|
| 0 | A **coach's practice goal** with a focus area is active (newest first), and its stat occurred | That stat | "Your coach's goal for your practice: Lag putts inside 1 metre." |
| 1 | A stat is **2 or more above the baseline** | That stat (the most worse, weighted) | Its difference from the baseline |
| 2 | The golfer's **goal focus area** (Preferences, in their order) has a stat, and it occurred in the round | That stat, whether it got worse, held level or **improved** | Worse: the difference. Otherwise "You chose putting as one of your goals", or "Better than your average — keep going with your goal: putting" |
| 3 | A stat got worse; without a baseline, any stat that occurred | The one that got most worse, weighted (or cost the most) | The difference, or why the stat matters |
| 4 | Nothing got worse, but some stat occurred | The one that cost the most strokes, **also when it went down** | "Penalties went down, but still cost you the most strokes — keep going" |
| 5 | No penalties, three-putts or blow-ups | "Keep it steady" | All at or better than the baseline |

Goal areas map to Putting → three-putts, Penalties → penalties, Consistency → blow-up
holes; Tee shots has no stat here yet. A goal whose stat was 0 is skipped: there's
nothing to work on.

Why this order: a large setback (1) is the most useful thing to act on next round,
whatever the goal. Otherwise the golfer's own choice (2) wins, as working on one thing
for a while beats a focus that jumps between stats every round, and an improving goal
gets encouragement rather than being dropped. A stat that improved can still be the
biggest cost (4), so it isn't excluded, but it's never presented as having got worse.

A coach's practice goal (0, M5, [coach-access.md](coach-access.md)) comes before
everything else while it's active, even a large setback, since the coach set it for weeks
and working on it is the point. Its stat uses the same mapping; a goal for tee shots, or
without a focus area, doesn't change the focus. Deliberately not done (yet): keeping the
same focus for a number of rounds regardless of the stats.

A coach's change to a goal refreshes the golfer's cached Home: the cache is cleared for the
user in any saved row's `UserId` or `GolferId` (#14, #226).

## Authentication

The API issues a short-lived **access token** (JWT, 15 minutes) and a long-lived
**refresh token** (14 days, rotated on every use, stored only as a hash).

| | Access token | Refresh token |
|---|---|---|
| Web | In memory only | `HttpOnly`, `Secure`, `SameSite=Strict` cookie scoped to `/auth`, so script can't read it |
| iOS | In memory | Keychain (`kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly`) |
| Android | In memory | Encrypted with an Android Keystore key, stored in DataStore |

**How the web app gets its cookie (#68).**
- **Opting in:** the web client sends `X-Refresh-Token-Mode: cookie` on register, login and
  refresh. The refresh token then arrives as the `gp_refresh` cookie (`HttpOnly`, `Secure`,
  `SameSite=Strict`, `Path=/auth`), and the body's `refreshToken` is `null`.
- **Using it:** `/auth/refresh` and `/auth/logout` read the cookie when the body has no
  token, so the web client sends an empty body. Logout clears the cookie.
- **Hosting:** the web app and the API are served from **the same site**, as sibling
  subdomains (for example `app.example.com` and `api.example.com`). A `SameSite=Strict`
  cookie therefore still reaches the API, while no other site can make a browser send it.
- **CORS:** requests from the web app are still cross-origin, so they need CORS with
  credentials. That's allowed **only on `/auth/*`**, and only for the origins in
  `Cors:AllowedOrigins`. The rest of the API is authorised by the bearer token and never
  accepts credentials.
- **Calling the API:** the web client sends `/auth/*` requests with
  `credentials: "include"`.

Every client follows the same flow: send the access token as `Authorization: Bearer`; on
a `401`, refresh once, retry the request, and go to the login screen if refreshing fails.
Concurrent requests share one refresh rather than each starting their own.

### Passwords

**Policy (#83)**, applied whenever a password is set, at registration and when it's
changed, following NIST SP 800-63B:
- 8 to 128 characters, counted as people see them (Unicode code points);
- any characters, spaces and emoji included, so a passphrase works; no rules about
  upper case, digits or symbols;
- not only spaces, and not the account's email address.

A password that breaks the policy is a `400` keyed by the field, with a message to show
next to it. Passwords set before the policy keep working at login. Checking new passwords
against lists of breached passwords would be the next step.

**Changing it:** `POST /me/password` takes the current and the new password.
- A wrong current password is a `400`, not a `401`, so the app stays signed in.
- Attempts share the per-user limit with `DELETE /me` (see "Rate limits").
- Every other session ends: their refresh tokens are revoked, so other devices sign out at
  their next refresh. **This device stays signed in.** Each access token carries a `sid`
  claim, the id of the refresh token issued with it, which tells the API which session to
  keep. Access tokens from before `sid` existed don't have one; changing the password with
  one of those ends every session, this one included.

### Rate limits

`/auth/*` is anonymous, so it's throttled to make guessing passwords slow (#6). Mobile
carriers put many users behind one public IP address (carrier-grade NAT), and so does a
golf club's Wi-Fi, so per-IP limits are sized for many real users per address (#85):

| Limit | Applies to | Default | Why |
|---|---|---|---|
| Per email | `login` | 5 per 5 minutes | Protects each account, from whatever IPs the guesses come |
| Per user | Password-confirmed actions: `POST /me/password`, `DELETE /me` | 5 per 5 minutes | A stolen access token can't be used to guess the password |
| Per IP, sign-in | `login`, `register` | A burst of 30, refilling at 10 a minute | Slows guessing across many accounts from one address, while a group signing up together gets through |
| Per IP, session | `refresh`, `logout` | 300 a minute | Every signed-in device refreshes every 15 minutes: an IP shared by 1,000 active users makes about 67 refreshes a minute. Refresh tokens are random 512-bit values, so there's nothing to guess |

Choices considered for #85, and why they weren't taken:
- **One shared per-IP limit, raised:** refreshes from many devices would still use up the
  allowance for signing in, and a limit high enough for them would let one address guess
  freely.
- **Counting only failed attempts:** the limiter admits a request before its outcome is
  known, so this would need its own bookkeeping in each action. The per-email limit
  already counts every attempt on an account.

**Behind a proxy**, the limits key on the client's address, which App Service passes in
`X-Forwarded-For`. `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (see
[deployment](deployment.md)) applies it, taking the **last** address in the header: the
one App Service appends. Addresses a client puts in the header itself come before it and
are ignored, so a client can't claim a fresh allowance; a test checks this. If another
proxy (Front Door, Application Gateway) is added in front of App Service, the last
address becomes that proxy's, and the forwarded-headers setup must be configured to
trust it before these limits work per client again.

## Client architecture

All three clients use the same layering, so a feature looks alike on every platform:

```mermaid
flowchart TB
    ui["Screens / views<br/>(platform UI)"] --> vm["View models / hooks<br/>screen state, user actions"]
    vm --> repo["Repositories<br/>auth, paging, error mapping"]
    repo --> client["Generated API client"]
    client --> http["HTTP + token handling"]
```

| | Web | iOS | Android |
|---|---|---|---|
| Language / UI | TypeScript, React 18, Vite | Swift 6, SwiftUI | Kotlin, Jetpack Compose, Material 3 |
| Minimum version | Last 2 versions of evergreen browsers | iOS 17 | Android 8.0 (API 26) |
| State | TanStack Query (server state), React state | `@Observable` view models | `ViewModel` + `StateFlow` |
| Navigation | React Router | `NavigationStack` + `TabView` | Navigation Compose |
| Dependency injection | Module imports | Initializer injection | Hilt |
| Charts | Recharts | Swift Charts | Vico |
| Tests | Vitest + Testing Library; Playwright end-to-end | Swift Testing; XCUITest | JUnit; Compose UI tests |
| Distribution | Azure Static Web Apps | TestFlight, then the App Store | Play internal testing, then Play |

### Errors

The API returns `ProblemDetails` for every error. Clients map them consistently:

| Status | Client behaviour |
|---|---|
| `400` with `errors` | Show each message next to its field. Clients also validate locally with the same rules, but the API stays the authority |
| `401` | Refresh and retry once, otherwise sign out |
| `404` | "Not found" state; the item may have been deleted on another device |
| `429` | Wait for `Retry-After`, then tell the user to try again |
| `5xx` / no network | Generic error with retry. Show the `traceId` in debug builds only |

### Paging

List endpoints take `skip` and `take` and return the total in `X-Total-Count`. Clients
load pages on scroll (infinite list) and stop at the total.

## Design system

`design/tokens.json` holds colours (including one colour per score pillar), typography
scale, spacing and corner radii. Each platform turns it into native constants: CSS
variables on the web, a Swift `enum` on iOS, a Compose theme on Android. Screens use only
tokens, never literal colours or sizes, so all three apps stay visually consistent and
support dark mode from day one.

Accessibility is part of "done" for every screen: WCAG 2.1 AA contrast, Dynamic Type and
font scaling, VoiceOver and TalkBack labels (including for charts), and touch targets of
at least 44×44 pt / 48×48 dp. All user-facing text goes through each platform's
localisation system from the start, English first.

## Observability and privacy

- **Crash and error reporting** in each client through Sentry's EU region (#119),
  sending no personal data. 5xx responses are reported with their `traceId`, so a client
  error can be matched to the API's logs. Setup: `docs/deployment.md` → "Crash reporting".
- **API telemetry** through Application Insights.
- **Privacy:** both stores require a privacy policy and a data declaration (App Store
  privacy labels, Google Play data safety form). The app stores golf statistics and an
  email address, has no ads, and does no tracking.

### Deleting an account

Users delete their account in the app (Profile → Delete account), as both stores require.
`DELETE /me` (#84) asks for the password and then, in one transaction, deletes:

| Data | Table |
|---|---|
| The account: email, display name, password hash, preferences, handicap | `Users` |
| Rounds, and each round's fitness score and micro-wins | `Rounds`, `FitnessScores`, `MicroWins` |
| Reflections | `Reflections` |
| Practice sessions | `PracticeSessions` |
| Baseline and monthly reviews | `UserBaselines`, `MonthlyReviews` |
| The activity log (rounds logged, scores computed, and so on) | `Events` |
| Sign-in sessions on every device | `RefreshTokens` |
| Password reset links | `PasswordResetTokens` |
| Coach invitations they sent, and those sent to their address | `CoachInvitations` |
| Their coaches' access to them, and their access as a coach to others | `CoachLinks` |
| Feedback threads on their rounds, reflections and sessions, and how far they've read | `FeedbackMessages`, `FeedbackReads` |
| Their coaches' log entries for messages in those threads, which name the golfer | `Events` (`FeedbackWritten`) |
| Practice goals their coaches set for them | `PracticeGoals` |
| What they subscribed to: provider ids, status and dates (no payment details) | `Subscriptions` |

What they wrote or set as a coach stays with the golfers it was written for, without the
author: feedback and practice goals show as from *a former coach* (`CoachId`, and
`AuthorId` on feedback, set to null).

Nothing is kept: no row in any table references the user afterwards, which a SQL Server
test checks for every column with a foreign key to `Users`. The API's log keeps one line,
"Account {id} deleted", whose id is a random GUID with nothing left to link it to.
Database backups follow the hosting's retention and are not edited.

**Signing out.** Every device is signed out at once:
- the refresh tokens are deleted, so no device can refresh;
- access tokens still within their 15 minutes are refused with `401`, because every
  request checks that its user still exists.

The app then clears its session. The web app also calls `POST /auth/logout`, which clears
its refresh cookie; `DELETE /me` can't, because only `/auth/*` requests carry the cookie.

**Mistakes.** A wrong password is a `400`, so the app stays signed in. Password attempts
are limited per user like login (5 per 5 minutes), so a stolen access token can't be used
to guess the password.

## Delivery phases

The GitHub milestones follow these phases. Status as of December 2026:

| Milestone | Goal | Status |
|---|---|---|
| **M1 Foundation** | Repository structure, OpenAPI spec and generated clients, CI per area, design tokens, and an app shell on each platform where a user can sign in | Done |
| **M2 MVP** | The core features on all three clients, and the API changes they need | Done for web and Android |
| **M3 Beta** | Web on staging, TestFlight and Play internal testing; crash reporting, accessibility pass, privacy policy, password reset | Done for web and Android |
| **M4 Launch** | Store listings, store review, production release | Done: web on 26 October 2026, then Android on Google Play |
| **M5 Coaching** | Coach access for adult golfers: invitations and sharing, feedback on rounds and practice, practice goals ([`coach-access.md`](coach-access.md)) | Done, on the API, web and Android |
| **M7 Payments** | Trial, subscriptions and the Coaching add-on, with Stripe on the web and Google Play on Android ([`payments.md`](payments.md)) | Live since 4 December 2026 |
| **M6 Juniors** | Junior accounts with a parent's consent, and belts and exams for juniors ([`junior-belts.md`](junior-belts.md)) | Planned |
| **M2–M6 iOS** | The same features on iOS | Paused: nobody on the team has a Mac or iPhone, and the iOS workflow is out of CI |
| **Later** | Offline support, push notifications, and more | Planned |

## Later: offline support

Not in v1, but v1 keeps it possible:

- Offline sync will need `POST /me/rounds` to accept an optional, client-generated round
  id (a UUID) and treat a repeat as the same round, so a retried upload can't create a
  duplicate. Today the API generates the id; this is an additive change for the offline
  feature.
- Writes go through the repository layer, where a local queue can be added without
  changing the screens.
- The API's validation and scoring are already deterministic, so a round synced late
  scores the same as one sent immediately.
