package com.golfprogress.app.data

import com.golfprogress.api.GolfProgressApi
import com.golfprogress.api.generated.apis.SubscriptionsApi
import com.golfprogress.api.generated.models.GooglePlayPurchaseRequest
import com.golfprogress.api.unwrap
import javax.inject.Inject

/** Subscribing in the app (#314, docs/payments.md → "API"): what the API needs to know about a purchase. */
interface SubscriptionRepository {
    /**
     * Sends a Google Play purchase to the API, which checks it with Play, records it and
     * acknowledges it. Harmless to send again. A 409 for someone subscribed already, or for a
     * purchase made for another account.
     */
    suspend fun recordGooglePlay(purchaseToken: String)
}

class ApiSubscriptionRepository
    @Inject
    constructor(
        private val api: GolfProgressApi,
    ) : SubscriptionRepository {
        override suspend fun recordGooglePlay(purchaseToken: String) {
            api.service<SubscriptionsApi>().recordGooglePlayPurchase(GooglePlayPurchaseRequest(purchaseToken)).unwrap()
        }
    }
