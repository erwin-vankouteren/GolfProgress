package com.golfprogress.app.subscription

import android.app.Activity
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.golfprogress.api.ApiProblem
import com.golfprogress.api.generated.models.SubscriptionResponse
import com.golfprogress.api.generated.models.UserResponse
import com.golfprogress.app.data.SubscriptionRepository
import com.golfprogress.app.ui.common.Load
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import javax.inject.Inject

/** Why subscribing didn't work. */
enum class SubscribeProblem {
    /** Play or the API failed. */
    Failed,
    CantConnect,

    /** Subscribed already: on the web, or in Play. */
    AlreadySubscribed,

    /** This Google account's subscription belongs to another GolfProgress account. */
    OtherAccount,
}

data class SubscriptionState(
    val me: UserResponse? = null,
    /** What Play offers; null inside when subscribing isn't available here. */
    val offers: Load<List<PlayOffer>?> = Load.Loading,
    val period: BillingPeriod = BillingPeriod.Month,
    /** Play's sheet is open, or the purchase is being recorded. */
    val busy: Boolean = false,
    /** Bought with a payment that takes time: it counts once it's paid. */
    val pending: Boolean = false,
    /** Bought; the plan follows in a moment. */
    val thanks: Boolean = false,
    val problem: SubscribeProblem? = null,
) {
    fun offer(
        product: PlayProduct,
        period: BillingPeriod,
    ): PlayOffer? = (offers as? Load.Loaded)?.value?.firstOrNull { it.product == product && it.period == period }
}

/**
 * Profile → Subscription in the app (#314, docs/payments.md): subscribe with Google Play, add
 * Coaching later as its own subscription, and manage it in Play. After buying, the purchase
 * goes to the API, which acknowledges it; the plan then comes from GET /me as everywhere.
 */
@HiltViewModel
class SubscriptionViewModel
    @Inject
    constructor(
        private val plan: PlanStore,
        private val billing: Billing,
        private val subscriptions: SubscriptionRepository,
    ) : ViewModel() {
        private val local = MutableStateFlow(SubscriptionState())

        val state: StateFlow<SubscriptionState> =
            combine(local, plan.me) { state, me -> state.copy(me = me) }
                .stateIn(viewModelScope, SharingStarted.Eagerly, SubscriptionState())

        init {
            viewModelScope.launch { plan.refresh() }
            loadOffers()
            viewModelScope.launch { billing.updates.collect(::onUpdate) }
        }

        fun retry() {
            local.update { it.copy(offers = Load.Loading) }
            loadOffers()
        }

        private fun loadOffers() {
            viewModelScope.launch {
                val offers =
                    try {
                        billing.offers()
                    } catch (e: CancellationException) {
                        throw e
                    } catch (_: Exception) {
                        null
                    }
                local.update { it.copy(offers = Load.Loaded(offers)) }
            }
        }

        fun choosePeriod(period: BillingPeriod) = local.update { it.copy(period = period, problem = null) }

        /** The subscription, for the chosen period. */
        fun subscribe(activity: Activity) = buy(activity, PlayProduct.Premium, state.value.period)

        /** Coaching, for the same period as the subscription it's added to. */
        fun addCoaching(activity: Activity) {
            val period =
                if (state.value.me
                        ?.subscription
                        ?.period == SubscriptionResponse.Period.Year
                ) {
                    BillingPeriod.Year
                } else {
                    BillingPeriod.Month
                }
            buy(activity, PlayProduct.Coaching, period)
        }

        private fun buy(
            activity: Activity,
            product: PlayProduct,
            period: BillingPeriod,
        ) {
            val current = state.value
            val me = current.me ?: return
            val offer = current.offer(product, period) ?: return
            if (current.busy) return
            local.update { it.copy(busy = true, problem = null, pending = false, thanks = false) }
            viewModelScope.launch {
                val opened =
                    try {
                        billing.buy(activity, offer, me.userId.toString())
                    } catch (e: CancellationException) {
                        throw e
                    } catch (_: Exception) {
                        false
                    }
                if (!opened) local.update { it.copy(busy = false, problem = SubscribeProblem.Failed) }
            }
        }

        private suspend fun onUpdate(update: PurchaseUpdate) {
            when (update) {
                is PurchaseUpdate.Purchased -> record(update.purchaseTokens)
                PurchaseUpdate.Pending -> local.update { it.copy(busy = false, pending = true) }
                PurchaseUpdate.Cancelled -> local.update { it.copy(busy = false) }
                PurchaseUpdate.AlreadyOwned -> local.update { it.copy(busy = false, problem = SubscribeProblem.OtherAccount) }
                PurchaseUpdate.Failed -> local.update { it.copy(busy = false, problem = SubscribeProblem.Failed) }
            }
        }

        private suspend fun record(tokens: List<String>) {
            local.update { it.copy(busy = true) }
            var problem: SubscribeProblem? = null
            for (token in tokens) {
                try {
                    subscriptions.recordGooglePlay(token)
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    problem = problemOf(e)
                }
            }
            plan.refresh()
            local.update { it.copy(busy = false, thanks = problem == null, problem = problem) }
            // Should the API have been slow to hear from Play, ask once more.
            if (problem == null && state.value.me?.plan != UserResponse.Plan.Subscribed) {
                delay(RECHECK_MILLIS)
                plan.refresh()
            }
        }

        private fun problemOf(e: Exception): SubscribeProblem =
            when {
                e is ApiProblem && e.type?.endsWith("/purchase-of-another-account") == true -> SubscribeProblem.OtherAccount
                e is ApiProblem && e.status == 409 -> SubscribeProblem.AlreadySubscribed
                e is ApiProblem -> SubscribeProblem.Failed
                // Offline: Play's notification still records it, and the next start sends it again.
                else -> SubscribeProblem.CantConnect
            }

        private companion object {
            const val RECHECK_MILLIS = 3_000L
        }
    }
