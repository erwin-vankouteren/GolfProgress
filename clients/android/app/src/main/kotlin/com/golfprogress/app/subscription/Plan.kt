package com.golfprogress.app.subscription

import androidx.compose.runtime.compositionLocalOf
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import com.golfprogress.api.generated.models.UserResponse
import com.golfprogress.app.data.SubscriptionRepository
import com.golfprogress.app.data.UserRepository
import dagger.hilt.android.lifecycle.HiltViewModel
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.time.Duration
import java.time.OffsetDateTime
import javax.inject.Inject
import javax.inject.Singleton

/*
 * The rules of a user's plan in the app (#314, docs/payments.md), as on the web (plan.ts).
 */

/** How many days before the trial ends the banner starts saying so. */
const val TRIAL_NOTICE_DAYS = 30L

sealed interface PlanBanner {
    data object ReadOnly : PlanBanner

    data class TrialEnding(
        val endsAt: OffsetDateTime,
    ) : PlanBanner
}

/**
 * The banner above every screen: read-only after the trial; while the trial runs out, when
 * it ends. Nothing in the launch period, for a subscriber, or while it's still far off.
 */
fun planBanner(
    me: UserResponse,
    now: OffsetDateTime = OffsetDateTime.now(),
): PlanBanner? {
    if (me.plan == UserResponse.Plan.ReadOnly) return PlanBanner.ReadOnly
    val endsAt = me.trialEndsAt ?: return null
    if (me.plan != UserResponse.Plan.Trial) return null
    return if (Duration.between(now, endsAt) <= Duration.ofDays(TRIAL_NOTICE_DAYS)) PlanBanner.TrialEnding(endsAt) else null
}

/** Whether the user can log and change their golf: not after the trial without a subscription. */
fun canLog(me: UserResponse?): Boolean = me?.plan != UserResponse.Plan.ReadOnly

/**
 * Whether the signed-in user can log and change their golf, for the screens that offer it.
 * True until the plan is known: the API refuses what isn't allowed anyway.
 */
val LocalCanLog = compositionLocalOf { true }

/** The signed-in user as last read, so every screen knows the plan. */
@Singleton
class PlanStore
    @Inject
    constructor(
        private val user: UserRepository,
    ) {
        private val mutableMe = MutableStateFlow<UserResponse?>(null)
        val me: StateFlow<UserResponse?> = mutableMe.asStateFlow()

        /** Reads the user again; keeps what was known when that fails. */
        suspend fun refresh() {
            try {
                mutableMe.value = user.me()
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                // Offline or the API is down: the plan stays as it was.
            }
        }
    }

/**
 * The plan for the main screen: the banner, and what can be logged. On start it also sends
 * the API any Play purchase that isn't acknowledged yet, in case the app stopped before it
 * could: until it is, Play would refund it after three days.
 */
@HiltViewModel
class PlanViewModel
    @Inject
    constructor(
        private val plan: PlanStore,
        private val billing: Billing,
        private val subscriptions: SubscriptionRepository,
    ) : ViewModel() {
        val me: StateFlow<UserResponse?> = plan.me

        init {
            viewModelScope.launch { sendUnacknowledged() }
        }

        fun refresh() {
            viewModelScope.launch { plan.refresh() }
        }

        private suspend fun sendUnacknowledged() {
            val tokens =
                try {
                    billing.unacknowledged()
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    emptyList()
                }
            var recorded = false
            for (token in tokens) {
                try {
                    subscriptions.recordGooglePlay(token)
                    recorded = true
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    // Another account's purchase, or offline: Play's notification records it anyway.
                }
            }
            if (recorded) plan.refresh()
        }
    }
