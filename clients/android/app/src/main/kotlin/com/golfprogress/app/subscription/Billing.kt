package com.golfprogress.app.subscription

import android.app.Activity
import android.content.Context
import com.android.billingclient.api.BillingClient
import com.android.billingclient.api.BillingClient.BillingResponseCode
import com.android.billingclient.api.BillingClient.ProductType
import com.android.billingclient.api.BillingClientStateListener
import com.android.billingclient.api.BillingFlowParams
import com.android.billingclient.api.BillingResult
import com.android.billingclient.api.PendingPurchasesParams
import com.android.billingclient.api.ProductDetails
import com.android.billingclient.api.Purchase
import com.android.billingclient.api.QueryProductDetailsParams
import com.android.billingclient.api.QueryPurchasesParams
import com.android.billingclient.api.queryProductDetails
import com.android.billingclient.api.queryPurchasesAsync
import dagger.Binds
import dagger.Module
import dagger.hilt.InstallIn
import dagger.hilt.android.qualifiers.ApplicationContext
import dagger.hilt.components.SingletonComponent
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.suspendCancellableCoroutine
import javax.inject.Inject
import javax.inject.Singleton
import kotlin.coroutines.resume

/**
 * The subscriptions in Play Console (docs/payments.md → "API"); the API checks purchases
 * against the same ids.
 */
enum class PlayProduct(
    val productId: String,
) {
    Premium("premium"),
    Coaching("coaching"),
}

enum class BillingPeriod(
    val basePlanId: String,
) {
    Month("monthly"),
    Year("yearly"),
}

/** A base plan that can be bought, with its price as Play formats it for this user. */
data class PlayOffer(
    val product: PlayProduct,
    val period: BillingPeriod,
    val price: String,
)

/** How Play's purchase sheet ended. */
sealed interface PurchaseUpdate {
    data class Purchased(
        val purchaseTokens: List<String>,
    ) : PurchaseUpdate

    /** Paid with a method that takes time, such as cash at a shop: it counts once it's paid. */
    data object Pending : PurchaseUpdate

    data object Cancelled : PurchaseUpdate

    /** This Google account has the subscription already, perhaps for another GolfProgress account. */
    data object AlreadyOwned : PurchaseUpdate

    data object Failed : PurchaseUpdate
}

/** Google Play's billing (#314), behind an interface so tests can stand in for Play. */
interface Billing {
    /** What each purchase sheet ended with. */
    val updates: Flow<PurchaseUpdate>

    /** What can be bought; null when Play's billing isn't available here, or the products aren't set up. */
    suspend fun offers(): List<PlayOffer>?

    /**
     * Opens Play's purchase sheet for [offer], bought for [accountId] (the user's id, which
     * the API matches the purchase to). Its result comes through [updates]; false when it
     * couldn't open.
     */
    suspend fun buy(
        activity: Activity,
        offer: PlayOffer,
        accountId: String,
    ): Boolean

    /** Purchases this Google account has that aren't acknowledged yet: perhaps never sent to the API. */
    suspend fun unacknowledged(): List<String>
}

@Singleton
class PlayBilling
    @Inject
    constructor(
        @ApplicationContext context: Context,
    ) : Billing {
        private val mutableUpdates = MutableSharedFlow<PurchaseUpdate>(extraBufferCapacity = 8)
        override val updates: Flow<PurchaseUpdate> = mutableUpdates.asSharedFlow()

        private val client =
            BillingClient
                .newBuilder(context)
                .setListener { result, purchases -> mutableUpdates.tryEmit(updateOf(result, purchases)) }
                .enablePendingPurchases(PendingPurchasesParams.newBuilder().enableOneTimeProducts().build())
                .enableAutoServiceReconnection()
                .build()

        private val details = mutableMapOf<PlayProduct, ProductDetails>()

        private suspend fun connected(): Boolean {
            if (client.isReady) return true
            return suspendCancellableCoroutine { continuation ->
                client.startConnection(
                    object : BillingClientStateListener {
                        override fun onBillingSetupFinished(result: BillingResult) {
                            if (continuation.isActive) continuation.resume(result.responseCode == BillingResponseCode.OK)
                        }

                        override fun onBillingServiceDisconnected() {
                            if (continuation.isActive) continuation.resume(false)
                        }
                    },
                )
            }
        }

        override suspend fun offers(): List<PlayOffer>? {
            if (!connected()) return null
            val params =
                QueryProductDetailsParams
                    .newBuilder()
                    .setProductList(
                        PlayProduct.entries.map {
                            QueryProductDetailsParams.Product
                                .newBuilder()
                                .setProductId(it.productId)
                                .setProductType(ProductType.SUBS)
                                .build()
                        },
                    ).build()
            val result = client.queryProductDetails(params)
            if (result.billingResult.responseCode != BillingResponseCode.OK) return null

            val offers = mutableListOf<PlayOffer>()
            for (productDetails in result.productDetailsList.orEmpty()) {
                val product = PlayProduct.entries.firstOrNull { it.productId == productDetails.productId } ?: continue
                details[product] = productDetails
                // Base plans only: offers (offerId set) such as free trials stay off.
                for (offer in productDetails.subscriptionOfferDetails.orEmpty().filter { it.offerId == null }) {
                    val period = BillingPeriod.entries.firstOrNull { it.basePlanId == offer.basePlanId } ?: continue
                    val price =
                        offer.pricingPhases.pricingPhaseList
                            .lastOrNull()
                            ?.formattedPrice ?: continue
                    offers += PlayOffer(product, period, price)
                }
            }
            return offers.ifEmpty { null }
        }

        override suspend fun buy(
            activity: Activity,
            offer: PlayOffer,
            accountId: String,
        ): Boolean {
            if (!connected()) return false
            val productDetails = details[offer.product] ?: return false
            val offerToken =
                productDetails.subscriptionOfferDetails
                    ?.firstOrNull { it.offerId == null && it.basePlanId == offer.period.basePlanId }
                    ?.offerToken ?: return false
            val params =
                BillingFlowParams
                    .newBuilder()
                    .setProductDetailsParamsList(
                        listOf(
                            BillingFlowParams.ProductDetailsParams
                                .newBuilder()
                                .setProductDetails(productDetails)
                                .setOfferToken(offerToken)
                                .build(),
                        ),
                    ).setObfuscatedAccountId(accountId)
                    .build()
            return client.launchBillingFlow(activity, params).responseCode == BillingResponseCode.OK
        }

        override suspend fun unacknowledged(): List<String> {
            if (!connected()) return emptyList()
            val result = client.queryPurchasesAsync(QueryPurchasesParams.newBuilder().setProductType(ProductType.SUBS).build())
            if (result.billingResult.responseCode != BillingResponseCode.OK) return emptyList()
            return result.purchasesList
                .filter { it.purchaseState == Purchase.PurchaseState.PURCHASED && !it.isAcknowledged }
                .map { it.purchaseToken }
        }

        private fun updateOf(
            result: BillingResult,
            purchases: List<Purchase>?,
        ): PurchaseUpdate =
            when (result.responseCode) {
                BillingResponseCode.OK -> {
                    val bought = purchases.orEmpty().filter { it.purchaseState == Purchase.PurchaseState.PURCHASED }
                    when {
                        bought.isNotEmpty() -> PurchaseUpdate.Purchased(bought.map { it.purchaseToken })
                        purchases.orEmpty().any { it.purchaseState == Purchase.PurchaseState.PENDING } -> PurchaseUpdate.Pending
                        else -> PurchaseUpdate.Failed
                    }
                }
                BillingResponseCode.USER_CANCELED -> PurchaseUpdate.Cancelled
                BillingResponseCode.ITEM_ALREADY_OWNED -> PurchaseUpdate.AlreadyOwned
                else -> PurchaseUpdate.Failed
            }
    }

/** Play's billing for the app; tests replace this module with a fake. */
@Module
@InstallIn(SingletonComponent::class)
abstract class BillingModule {
    @Binds
    abstract fun billing(billing: PlayBilling): Billing
}
