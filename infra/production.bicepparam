using 'main.bicep'

// docs/deployment.md → "API", step 1.
param environment = 'production'
param webOrigin = 'https://golfprogress.app'
param apiUrl = 'https://api.golfprogress.app'
param sqlAdminGroupName = 'golfprogress-sql-admins'
param sqlAdminGroupObjectId = 'cb9a578b-1382-4b3a-8cd5-fac0370085e4'
// Production needs password reset to send its emails (docs/deployment.md → "Email").
param emailDomain = 'golfprogress.app'
// Set once the domain is verified: it switches sending on.
param emailSenderAddress = 'DoNotReply@golfprogress.app'
param alertEmail = 'erwin.vankouteren@outlook.com'
// Raise these to make older apps show "update required". Android 1.2.1 is the first with
// subscriptions done right; older ones can't subscribe, or can't reach Coaching to
// cancel it (raised 2026-12-03).
param minimumVersions = { ios: '1.0.0', android: '1.2.1', web: '1.0.0' }
// Google Play subscriptions (docs/payments.md → "Setup outside the code"): the push
// subscription play-push-production on the topic play-notifications. The API's service
// account key is in the production Key Vault as google-play-service-account.
param googlePlay = {
  pushAudience: 'https://api.golfprogress.app/webhooks/google-play'
  pushServiceAccount: 'play-push@golfprogress-release.iam.gserviceaccount.com'
}
// Stripe live prices (docs/payments.md → "Setup outside the code"). The secret key and
// webhook secret are in the production Key Vault as stripe-secret-key and
// stripe-webhook-secret: put them there before deploying this.
param stripePrices = {
  premiumMonth: 'price_1UeBzF0mE1am7zBuWO1NVnRf'
  premiumYear: 'price_1UeC080mE1am7zBuDyKetWWJ'
  coachingMonth: 'price_1UeC0Z0mE1am7zBuK8VZLGcX'
  coachingYear: 'price_1UeC1G0mE1am7zBuKgvMgEJA'
}
// Subscriptions start (docs/payments.md → "Existing accounts"): a trial ends 30 days after
// sign-up, or after this date, whichever is later. Set on 2026-12-03, with no accounts yet.
param paymentsLaunchDate = '2026-12-04T00:00:00Z'
