# Store data declarations

> **DRAFT for review (#121).** The answers both stores ask for before an app can go to
> testers outside your team. They follow from the [privacy policy](privacy-policy.md) and
> what the code collects; recheck them whenever either changes. Items marked **Decide**
> need your call.

## What the apps collect

| Data | Where it comes from | Linked to the user | Purpose |
|---|---|---|---|
| Email address | Create account | Yes | Sign-in, password reset |
| Name (display name) | Create account, Profile | Yes | Shown in the app |
| Golf rounds, notes, reflections, practice sessions, practice goals | Entered by the user, or a goal by their coach | Yes | The service itself |
| Feedback messages between a golfer and their coach (#212) | Written by either of them | Yes | The service itself |
| Profile details (handicap, typical score, preferences) | Profile | Yes | The service itself |
| The coach's email address, on an invitation (#183) | Typed in by the golfer | Yes, to the golfer who invites | Sending the invitation |
| Coach links: who coaches whom, and what's shared | Invitations being accepted | Yes | The service itself |
| Activity log (round logged, score computed; ids and dates only) | The API | Yes | App functionality, security |
| Subscription (plan, period, status, renewal date; the Google Play purchase token or Stripe ids) | Subscribing in the app or on the web; Google Play and Stripe | Yes | Giving access to what was paid for |
| Crash and error reports (app version, device model, OS, stack trace, request id) | Crash reporting (#119), see below | No: no user, account or install id is attached | Fixing crashes |

### Crash reports

Sentry, in its EU region (`*.de.sentry.io`), receives crashes, ANRs (Android), uncaught
errors and React render errors (web), and every 5xx response from the API, tagged with
its `traceId` (`api.traceId`) to find it in Application Insights. Each report carries
the stack trace, the release, the device model and OS (Android) or browser (web), the
locale, and breadcrumbs: screens visited and the paths of API calls, without query
strings. The clients leave out, in code (`clients/web/src/monitoring/crashReporting.ts`,
`clients/android/…/monitoring/CrashReporting.kt`):

- the user and Sentry's own install id, and the IP address (Sentry is told not to infer
  it; also switch on **Prevent Storing of IP Addresses** in the project's settings);
- cookies, request headers and bodies, and query strings (the password reset token);
- console output (web); screenshots, view hierarchy and sessions (Android).

Round notes and reflections never appear: the API's responses aren't recorded, and the
apps don't put user content in error messages.

Not collected: location, contacts, photos, files, advertising ids, browsing history,
payment details, health records. No data is sold or shared with third parties; Azure and
the crash reporting provider act on our behalf, which neither store counts as sharing.
No advertising or analytics SDKs, and no tracking across apps or websites.

### Sharing with a coach

A golfer can let a coach, another user, see their display name, rounds, scores and
progress, and if they choose, their reflections, notes and practice. Only after the golfer
invites that coach by email and chooses what to share, and the coach accepts; never
their email address. See the privacy policy, "Sharing with your coach".

Google's "sharing" is transferring data to a third party, meaning an organisation other
than us or our service providers, and it excepts transfers from "a specific
user-initiated action, where the user reasonably expects the data to be shared". An
individual coach the golfer invites, on a screen listing what they'll see, fits that
exception, so the form stays **not shared**. Apple's label has no question about data
visible to other users; only the data types count, and those are already declared.
Recheck this if coaches ever become organisations (academies) or are found another way
than by the golfer's own invitation.

## Google Play: data safety form

**Data collection and security**
- Does the app collect or share any of the required user data types? **Yes, collected; not shared.**
- Is all user data encrypted in transit? **Yes** (HTTPS only; HSTS on the API).
- Do you provide a way for users to request that their data is deleted? **Yes**, in the
  app (Profile → Delete account). Play also asks for a **web link** where users can ask
  for deletion: `https://golfprogress.app/privacy`, whose "Deleting your account" explains
  how, in the apps and the web app, or by email.

**Data types**

| Category → type | Collected | Shared | Required or optional | Purposes |
|---|---|---|---|---|
| Personal info → Email address (the user's, and optionally the address of a coach they invite) | Yes | No | Required | Account management, App functionality |
| Personal info → Name | Yes | No | Required | Account management, App functionality |
| App activity → Other user-generated content (rounds, notes, reflections, practice, practice goals) | Yes | No | Required | App functionality |
| Messages → Other in-app messages (feedback between a golfer and their coach) | Yes | No | Optional | App functionality |
| App activity → App interactions (activity log) | Yes | No | Required | App functionality, Fraud prevention, security and compliance |
| Financial info → Purchase history (the subscription, its status and renewal date) | Yes | No | Optional: only for someone who subscribes | App functionality, Account management |
| Financial info → User payment info | No: Google Play takes the payment, and the app never sees card details | | | |
| App info and performance → Crash logs | Yes | No | Required | App functionality (fixing crashes) |
| App info and performance → Diagnostics | Yes | No | Required | App functionality |
| Device or other IDs | No: the crash reports carry no install or device id | | | |
| Health and fitness → Fitness info | **Decide:** golf rounds are sports performance; if you treat them as "information about physical exercise", declare them here as well | No | Required | App functionality |

Data is processed ephemerally? **No** for all of the above: it's stored.

**Advertising ID** (Policy → App content): Does your app use advertising ID? **No.** The
release build asks only for internet access and network state; no library adds the
`com.google.android.gms.permission.AD_ID` permission. Recheck the merged manifest
(`app/build/intermediates/merged_manifest/release`) when adding a library, especially an
analytics or ads SDK.

## App Store: App Privacy ("nutrition label")

**Do you or your third-party partners collect data from this app?** Yes.

**Tracking:** No data is used to track users.

| Data type | Linked to the user | Used for tracking | Purposes |
|---|---|---|---|
| Contact Info → Email Address (including a coach's, typed in on an invitation) | Yes | No | App Functionality |
| Contact Info → Name | Yes | No | App Functionality |
| User Content → Other User Content (rounds, notes, reflections, practice, practice goals, feedback messages) | Yes | No | App Functionality |
| Usage Data → Product Interaction (activity log) | Yes | No | App Functionality |
| Purchases → Purchase History (the subscription), once iOS sells subscriptions | Yes | No | App Functionality |
| Diagnostics → Crash Data | No | No | App Functionality |
| Diagnostics → Performance Data | No | No | App Functionality |
| Health & Fitness → Fitness | **Decide**, as for Google Play | No | App Functionality |

Neither store's **Contacts** type applies to a coach's address: it's typed in by hand, and
the apps don't read the phone's address book.

Apple also requires in-app account deletion for apps with sign-up: done (#84,
Profile → Delete account).

## Before submitting

- [x] The privacy policy is published, and its URL is set in both store listings and the
      apps' About screens.
- [ ] Crash reporting (#119) is configured as described in "Crash reports" above, with
      Prevent Storing of IP Addresses switched on in both Sentry projects.
- [ ] The **Decide** items above are settled.
- [x] Coaching: the data safety form above is entered in Play Console (submitted 2026-11-21,
      adding Other in-app messages for feedback).
- [ ] Coaching on iOS: the App Privacy answers above are entered in App Store Connect.
- [x] Subscriptions: **Financial info → Purchase history** added to the data safety form in
      Play Console (submitted 2026-12-03; Monitor and improve → Policy and programs → App content → Data safety).
- [ ] Subscriptions: the Play listing shows **Contains in-app purchases** (Play adds it once
      subscriptions are active; check Store presence → Main store listing).
