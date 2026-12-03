package com.golfprogress.app.subscription

import androidx.activity.compose.LocalActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.hilt.navigation.compose.hiltViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.golfprogress.api.generated.models.SubscriptionResponse
import com.golfprogress.api.generated.models.UserResponse
import com.golfprogress.app.BuildConfig
import com.golfprogress.app.R
import com.golfprogress.app.ui.common.Load
import com.golfprogress.app.ui.common.SectionCard
import com.golfprogress.app.ui.common.currentLocale
import com.golfprogress.app.ui.common.isOnline
import com.golfprogress.app.ui.theme.DesignTokens
import java.time.OffsetDateTime
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle

/**
 * Where Play manages this app's subscriptions. Without Coaching: the GolfProgress
 * subscription's own page. With it: the Play Store's list of subscriptions, since Coaching
 * is a second subscription there, and a page for one of them leaves no way to the other.
 */
fun manageInPlayUrl(withCoaching: Boolean = false): String =
    if (withCoaching) {
        "https://play.google.com/store/account/subscriptions"
    } else {
        "https://play.google.com/store/account/subscriptions?sku=${PlayProduct.Premium.productId}&package=${BuildConfig.APPLICATION_ID}"
    }

/** Profile → Subscription (#314). */
@Composable
fun SubscriptionCard(viewModel: SubscriptionViewModel = hiltViewModel()) {
    val state by viewModel.state.collectAsStateWithLifecycle()
    val activity = LocalActivity.current
    SubscriptionContent(
        state = state,
        onChoosePeriod = viewModel::choosePeriod,
        onSubscribe = { activity?.let(viewModel::subscribe) },
        onAddCoaching = { activity?.let(viewModel::addCoaching) },
        onRetry = viewModel::retry,
    )
}

/**
 * The plan, and what can be done about it: subscribe with Google Play for a month or a year;
 * add Coaching to a Play subscription; manage it in Play. A subscription from the web is
 * changed there: the app never points to the web to pay (Play's payments policy).
 */
@Composable
fun SubscriptionContent(
    state: SubscriptionState,
    onChoosePeriod: (BillingPeriod) -> Unit,
    onSubscribe: () -> Unit,
    onAddCoaching: () -> Unit,
    onRetry: () -> Unit,
    online: Boolean = isOnline(),
) {
    val me = state.me ?: return
    SectionCard(R.string.subscription) {
        val subscription = me.subscription
        when {
            subscription != null -> Subscribed(state, subscription, onAddCoaching, online)
            // The launch period: nothing to pay for yet.
            me.plan == UserResponse.Plan.Trial && me.trialEndsAt == null -> Text(stringResource(R.string.plan_launch))
            else -> {
                Text(
                    if (me.plan == UserResponse.Plan.ReadOnly || me.trialEndsAt == null) {
                        stringResource(R.string.plan_read_only)
                    } else {
                        stringResource(R.string.trial_ends_on, longDate(me.trialEndsAt!!))
                    },
                )
                SubscribeForm(state, onChoosePeriod, onSubscribe, onRetry, online)
            }
        }
        Messages(state)
    }
}

@Composable
private fun Subscribed(
    state: SubscriptionState,
    subscription: SubscriptionResponse,
    onAddCoaching: () -> Unit,
    online: Boolean,
) {
    val plan =
        stringResource(
            if (subscription.period ==
                SubscriptionResponse.Period.Year
            ) {
                R.string.subscribed_yearly
            } else {
                R.string.subscribed_monthly
            },
        )
    Text(
        if (subscription.coachingAddOn) "$plan · ${stringResource(R.string.coaching_included)}" else plan,
        style = MaterialTheme.typography.bodyLarge,
    )
    subscription.cancelsAt?.let { Text(stringResource(R.string.subscription_cancels, longDate(it))) }
        ?: subscription.renewsAt?.let { Text(stringResource(R.string.subscription_renews, longDate(it))) }

    if (subscription.source == SubscriptionResponse.Source.Stripe) {
        Hint(stringResource(R.string.managed_on_the_web))
        return
    }

    if (!subscription.coachingAddOn) {
        val period = if (subscription.period == SubscriptionResponse.Period.Year) BillingPeriod.Year else BillingPeriod.Month
        state.offer(PlayProduct.Coaching, period)?.let { offer ->
            Hint(stringResource(R.string.coaching_hint))
            Button(
                onClick = onAddCoaching,
                enabled = online && !state.busy,
                modifier = Modifier.heightIn(min = DesignTokens.touchTarget),
            ) { Text(stringResource(R.string.add_coaching_for, perPeriod(offer))) }
        }
    }
    val uriHandler = LocalUriHandler.current
    OutlinedButton(
        onClick = { uriHandler.openUri(manageInPlayUrl(withCoaching = subscription.coachingAddOn)) },
        modifier = Modifier.heightIn(min = DesignTokens.touchTarget),
    ) { Text(stringResource(R.string.manage_in_google_play)) }
}

@Composable
private fun SubscribeForm(
    state: SubscriptionState,
    onChoosePeriod: (BillingPeriod) -> Unit,
    onSubscribe: () -> Unit,
    onRetry: () -> Unit,
    online: Boolean,
) {
    when (val offers = state.offers) {
        Load.Loading -> return
        is Load.Failed -> return
        is Load.Loaded ->
            if (offers.value == null) {
                Hint(stringResource(R.string.subscription_unavailable))
                OutlinedButton(onClick = onRetry, modifier = Modifier.heightIn(min = DesignTokens.touchTarget)) {
                    Text(stringResource(R.string.try_again))
                }
                return
            }
    }

    Text(stringResource(R.string.billing_period), style = MaterialTheme.typography.labelLarge)
    Column(Modifier.selectableGroup()) {
        BillingPeriod.entries.forEach { period ->
            val offer = state.offer(PlayProduct.Premium, period) ?: return@forEach
            Row(
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .heightIn(min = DesignTokens.touchTarget)
                        .selectable(selected = state.period == period, onClick = { onChoosePeriod(period) }, role = Role.RadioButton),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                RadioButton(selected = state.period == period, onClick = null)
                Text(
                    perPeriod(offer),
                    style = MaterialTheme.typography.bodyLarge,
                    modifier = Modifier.padding(start = DesignTokens.Spacing.sm),
                )
            }
        }
    }
    Hint(stringResource(R.string.coaching_after_subscribing))
    if (!online) Hint(stringResource(R.string.offline_cant_subscribe))
    Button(
        onClick = onSubscribe,
        enabled = online && !state.busy && state.offer(PlayProduct.Premium, state.period) != null,
        modifier = Modifier.heightIn(min = DesignTokens.touchTarget),
    ) { Text(stringResource(if (state.busy) R.string.working else R.string.subscribe)) }
}

@Composable
private fun Messages(state: SubscriptionState) {
    val text =
        when {
            state.problem == SubscribeProblem.AlreadySubscribed -> stringResource(R.string.already_subscribed)
            state.problem == SubscribeProblem.OtherAccount -> stringResource(R.string.purchase_of_another_account)
            state.problem == SubscribeProblem.CantConnect -> stringResource(R.string.subscribed_offline)
            state.problem == SubscribeProblem.Failed -> stringResource(R.string.subscribe_failed)
            state.pending -> stringResource(R.string.purchase_pending)
            state.thanks && state.me?.plan != UserResponse.Plan.Subscribed -> stringResource(R.string.subscription_done)
            else -> return
        }
    val error = state.problem != null && state.problem != SubscribeProblem.CantConnect
    Text(
        text,
        style = MaterialTheme.typography.bodyMedium,
        color = if (error) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurfaceVariant,
        modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
    )
}

/**
 * Above every screen (#314): read-only after the trial, or when the trial ends, with a way to
 * Subscribe. Nothing in the launch period or for a subscriber.
 */
@Composable
fun PlanBannerBar(
    banner: PlanBanner?,
    onSubscribe: () -> Unit,
) {
    banner ?: return
    Column(
        modifier =
            Modifier
                .fillMaxWidth()
                .background(MaterialTheme.colorScheme.secondaryContainer)
                .padding(horizontal = DesignTokens.Spacing.lg, vertical = DesignTokens.Spacing.sm)
                .semantics { liveRegion = LiveRegionMode.Polite },
        verticalArrangement = Arrangement.spacedBy(DesignTokens.Spacing.xs),
    ) {
        Text(
            when (banner) {
                PlanBanner.ReadOnly -> stringResource(R.string.read_only_banner)
                is PlanBanner.TrialEnding -> stringResource(R.string.trial_ending_banner, longDate(banner.endsAt))
            },
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSecondaryContainer,
        )
        Button(onClick = onSubscribe, modifier = Modifier.heightIn(min = DesignTokens.touchTarget)) {
            Text(stringResource(R.string.subscribe))
        }
    }
}

@Composable
private fun Hint(text: String) {
    Text(text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
}

@Composable
private fun perPeriod(offer: PlayOffer): String =
    stringResource(if (offer.period == BillingPeriod.Year) R.string.price_per_year else R.string.price_per_month, offer.price)

@Composable
private fun longDate(date: OffsetDateTime): String =
    date.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.LONG).withLocale(currentLocale()))
