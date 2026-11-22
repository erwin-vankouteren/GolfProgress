package com.golfprogress.app.testing

import android.app.Activity
import com.golfprogress.app.data.SubscriptionRepository
import com.golfprogress.app.subscription.Billing
import com.golfprogress.app.subscription.BillingModule
import com.golfprogress.app.subscription.BillingPeriod
import com.golfprogress.app.subscription.PlayOffer
import com.golfprogress.app.subscription.PlayProduct
import com.golfprogress.app.subscription.PurchaseUpdate
import dagger.Module
import dagger.Provides
import dagger.hilt.components.SingletonComponent
import dagger.hilt.testing.TestInstallIn
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow

/** Google Play's billing in memory: [finish] ends the purchase sheet as Play would. */
class FakeBilling(
    var offers: List<PlayOffer>? = defaultOffers,
    var unacknowledged: List<String> = emptyList(),
) : Billing {
    private val mutableUpdates = MutableSharedFlow<PurchaseUpdate>(extraBufferCapacity = 8)
    override val updates: Flow<PurchaseUpdate> = mutableUpdates

    val bought = mutableListOf<Pair<PlayOffer, String>>()

    override suspend fun offers(): List<PlayOffer>? = offers

    override suspend fun buy(
        activity: Activity,
        offer: PlayOffer,
        accountId: String,
    ): Boolean {
        bought += offer to accountId
        return true
    }

    override suspend fun unacknowledged(): List<String> = unacknowledged

    suspend fun finish(update: PurchaseUpdate) = mutableUpdates.emit(update)

    companion object {
        val defaultOffers =
            listOf(
                PlayOffer(PlayProduct.Premium, BillingPeriod.Month, "€2.99"),
                PlayOffer(PlayProduct.Premium, BillingPeriod.Year, "€29.00"),
                PlayOffer(PlayProduct.Coaching, BillingPeriod.Month, "€1.99"),
                PlayOffer(PlayProduct.Coaching, BillingPeriod.Year, "€19.00"),
            )
    }
}

/** The API's side of a Play purchase: [failWith] makes recording throw. */
class FakeSubscriptionRepository : SubscriptionRepository {
    val recorded = mutableListOf<String>()
    var failWith: Exception? = null

    /** Called after a token is recorded, e.g. to make GET /me show the subscription. */
    var onRecorded: (String) -> Unit = {}

    override suspend fun recordGooglePlay(purchaseToken: String) {
        failWith?.let { throw it }
        recorded += purchaseToken
        onRecorded(purchaseToken)
    }
}

@Module
@TestInstallIn(components = [SingletonComponent::class], replaces = [BillingModule::class])
object FakeBillingModule {
    @Provides
    fun billing(): Billing = FakeRepositories.billing
}
