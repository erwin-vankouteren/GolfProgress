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
// Raise these to make older apps show "update required".
param minimumVersions = { ios: '1.0.0', android: '1.0.0', web: '1.0.0' }
// Google Play subscriptions (docs/payments.md → "Setup outside the code"): the push
// subscription play-push-production on the topic play-notifications. The API's service
// account key is in the production Key Vault as google-play-service-account.
param googlePlay = {
  pushAudience: 'https://api.golfprogress.app/webhooks/google-play'
  pushServiceAccount: 'play-push@golfprogress-release.iam.gserviceaccount.com'
}
