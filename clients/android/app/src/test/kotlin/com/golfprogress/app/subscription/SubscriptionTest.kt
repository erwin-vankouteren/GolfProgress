package com.golfprogress.app.subscription

import android.app.Activity
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isHeading
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.junit4.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import com.golfprogress.api.ApiProblem
import com.golfprogress.api.generated.models.SubscriptionResponse
import com.golfprogress.api.generated.models.UserResponse
import com.golfprogress.app.HiltTestActivity
import com.golfprogress.app.navigation.MainScreen
import com.golfprogress.app.rounds.RoundsListContent
import com.golfprogress.app.rounds.RoundsListState
import com.golfprogress.app.testing.FakeBilling
import com.golfprogress.app.testing.FakeRepositories
import com.golfprogress.app.testing.FakeSubscriptionRepository
import com.golfprogress.app.testing.FakeUserRepository
import com.golfprogress.app.testing.Fixtures
import com.golfprogress.app.ui.common.Load
import com.golfprogress.app.ui.common.LocalOnline
import com.golfprogress.app.ui.theme.GolfProgressTheme
import dagger.hilt.android.testing.HiltAndroidRule
import dagger.hilt.android.testing.HiltAndroidTest
import dagger.hilt.android.testing.HiltTestApplication
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.OffsetDateTime
import java.time.ZoneOffset

private val now = OffsetDateTime.of(2027, 1, 10, 12, 0, 0, 0, ZoneOffset.UTC)

private fun playSubscription(
    coaching: Boolean = false,
    source: SubscriptionResponse.Source = SubscriptionResponse.Source.GooglePlay,
) = SubscriptionResponse(
    source = source,
    period = SubscriptionResponse.Period.Month,
    renewsAt = now.plusDays(20),
    cancelsAt = null,
    coachingAddOn = coaching,
)

/** The plan's rules (#314), as on the web (plan.ts). */
class PlanRulesTest {
    @Test
    fun `the banner shows read-only, and the trial's end in its last 30 days`() {
        assertEquals(PlanBanner.ReadOnly, planBanner(Fixtures.user(plan = UserResponse.Plan.ReadOnly), now))
        val ending = now.plusDays(10)
        assertEquals(PlanBanner.TrialEnding(ending), planBanner(Fixtures.user(trialEndsAt = ending), now))
        assertNull(planBanner(Fixtures.user(trialEndsAt = now.plusDays(31)), now))
    }

    @Test
    fun `no banner in the launch period or for a subscriber`() {
        assertNull(planBanner(Fixtures.user(trialEndsAt = null), now))
        assertNull(planBanner(Fixtures.user(plan = UserResponse.Plan.Subscribed, trialEndsAt = now.minusDays(1)), now))
    }

    @Test
    fun `only read-only stops logging, and not knowing the plan yet doesn't`() {
        assertFalse(canLog(Fixtures.user(plan = UserResponse.Plan.ReadOnly)))
        assertTrue(canLog(Fixtures.user(plan = UserResponse.Plan.Subscribed)))
        assertTrue(canLog(null))
    }

    @Test
    fun `manage in Play opens the list of subscriptions with Coaching, so it can be cancelled too`() {
        assertEquals(
            "https://play.google.com/store/account/subscriptions?sku=premium&package=com.golfprogress.app",
            manageInPlayUrl(withCoaching = false),
        )
        assertEquals("https://play.google.com/store/account/subscriptions", manageInPlayUrl(withCoaching = true))
    }
}

/** Profile → Subscription's states (#314). */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class SubscriptionContentTest {
    @get:Rule
    val compose = createComposeRule()

    private var subscribed = 0
    private var coachingAdded = 0
    private var chosen: BillingPeriod? = null

    private fun show(state: SubscriptionState) {
        compose.setContent {
            GolfProgressTheme {
                CompositionLocalProvider(LocalOnline provides true) {
                    SubscriptionContent(
                        state = state,
                        onChoosePeriod = { chosen = it },
                        onSubscribe = { subscribed++ },
                        onAddCoaching = { coachingAdded++ },
                        onRetry = {},
                    )
                }
            }
        }
    }

    private fun loaded(
        me: UserResponse,
        offers: List<PlayOffer>? = FakeBilling.defaultOffers,
    ) = SubscriptionState(me = me, offers = Load.Loaded(offers))

    @Test
    fun inTheTrial_itOffersPlaysPrices_AndSubscribes() {
        show(loaded(Fixtures.user(trialEndsAt = now.plusDays(10))))

        compose.onNodeWithText("Your free trial runs until", substring = true).assertIsDisplayed()
        compose.onNodeWithText("€29.00 a year").performClick()
        assertEquals(BillingPeriod.Year, chosen)
        compose.onNodeWithText("€2.99 a month").assertIsDisplayed()
        compose.onNodeWithText("Subscribe").performClick()
        assertEquals(1, subscribed)
    }

    @Test
    fun aPlaySubscription_canAddCoaching_AndIsManagedInPlay() {
        show(loaded(Fixtures.user(plan = UserResponse.Plan.Subscribed, subscription = playSubscription())))

        compose.onNodeWithText("Monthly subscription").assertIsDisplayed()
        compose.onNodeWithText("Renews on", substring = true).assertIsDisplayed()
        compose.onNodeWithText("Add Coaching, €1.99 a month").performClick()
        assertEquals(1, coachingAdded)
        compose.onNodeWithText("Manage in Google Play").assertIsDisplayed()
    }

    @Test
    fun withCoaching_itSaysSo_AndOffersNoMore() {
        show(loaded(Fixtures.user(plan = UserResponse.Plan.Subscribed, subscription = playSubscription(coaching = true))))

        compose.onNodeWithText("Monthly subscription · Coaching included").assertIsDisplayed()
        compose.onNodeWithText("Add Coaching", substring = true).assertDoesNotExist()
    }

    @Test
    fun aSubscriptionFromTheWeb_isChangedThere_WithoutALinkToPay() {
        show(
            loaded(
                Fixtures.user(
                    plan = UserResponse.Plan.Subscribed,
                    subscription = playSubscription(source = SubscriptionResponse.Source.Stripe),
                ),
            ),
        )

        compose.onNodeWithText("You subscribed on the GolfProgress website", substring = true).assertIsDisplayed()
        compose.onNodeWithText("Manage in Google Play").assertDoesNotExist()
        compose.onNodeWithText("Add Coaching", substring = true).assertDoesNotExist()
    }

    @Test
    fun inTheLaunchPeriod_thereIsNothingToPay() {
        show(loaded(Fixtures.user(trialEndsAt = null)))

        compose.onNodeWithText("GolfProgress is free during its launch period.").assertIsDisplayed()
        compose.onNodeWithText("Subscribe").assertDoesNotExist()
    }

    @Test
    fun withoutPlayBilling_itSaysSubscribingIsntAvailable() {
        show(loaded(Fixtures.user(plan = UserResponse.Plan.ReadOnly, trialEndsAt = now.minusDays(1)), offers = null))

        compose.onNodeWithText("Your free trial has ended.").assertIsDisplayed()
        compose.onNodeWithText("Subscribing isn't available at the moment.").assertIsDisplayed()
        compose.onNodeWithText("Subscribe").assertDoesNotExist()
    }
}

/** Buying with Play and telling the API (#314). */
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class SubscriptionViewModelTest {
    private val user = FakeUserRepository(me = { Fixtures.user(trialEndsAt = now.plusDays(10)) })
    private val billing = FakeBilling()
    private val subscriptions = FakeSubscriptionRepository()
    private val activity: Activity = Robolectric.buildActivity(Activity::class.java).get()

    @Before
    fun mainDispatcher() = Dispatchers.setMain(UnconfinedTestDispatcher())

    @After
    fun reset() = Dispatchers.resetMain()

    private fun viewModel() = SubscriptionViewModel(PlanStore(user), billing, subscriptions)

    @Test
    fun buyingSendsThePurchaseToTheApi_AndTheNewPlanShows() =
        runTest {
            val viewModel = viewModel()
            viewModel.choosePeriod(BillingPeriod.Year)
            viewModel.subscribe(activity)

            val (offer, account) = billing.bought.single()
            assertEquals(PlayProduct.Premium to BillingPeriod.Year, offer.product to offer.period)
            assertEquals(Fixtures.userId.toString(), account)
            assertTrue(viewModel.state.value.busy)

            subscriptions.onRecorded = {
                user.me = { Fixtures.user(plan = UserResponse.Plan.Subscribed, subscription = playSubscription()) }
            }
            billing.finish(PurchaseUpdate.Purchased(listOf("tok_1")))

            assertEquals(listOf("tok_1"), subscriptions.recorded)
            val state = viewModel.state.value
            assertFalse(state.busy)
            assertEquals(UserResponse.Plan.Subscribed, state.me?.plan)
            assertNull(state.problem)
        }

    @Test
    fun coachingIsBoughtForTheSubscriptionsPeriod() =
        runTest {
            user.me = {
                Fixtures.user(
                    plan = UserResponse.Plan.Subscribed,
                    subscription = playSubscription().copy(period = SubscriptionResponse.Period.Year),
                )
            }
            viewModel().addCoaching(activity)

            val offer = billing.bought.single().first
            assertEquals(PlayProduct.Coaching to BillingPeriod.Year, offer.product to offer.period)
        }

    @Test
    fun theApisRefusals_AreExplained() =
        runTest {
            val viewModel = viewModel()
            subscriptions.failWith = ApiProblem(409, type = "https://golfprogress.app/problems/already-subscribed")
            billing.finish(PurchaseUpdate.Purchased(listOf("tok_1")))
            assertEquals(SubscribeProblem.AlreadySubscribed, viewModel.state.value.problem)

            subscriptions.failWith = ApiProblem(409, type = "https://golfprogress.app/problems/purchase-of-another-account")
            billing.finish(PurchaseUpdate.Purchased(listOf("tok_2")))
            assertEquals(SubscribeProblem.OtherAccount, viewModel.state.value.problem)
        }

    @Test
    fun aPendingPayment_aCancelledSheet_AndAnAccountThatOwnsItAlready() =
        runTest {
            val viewModel = viewModel()
            billing.finish(PurchaseUpdate.Pending)
            assertTrue(viewModel.state.value.pending)

            viewModel.subscribe(activity)
            billing.finish(PurchaseUpdate.Cancelled)
            assertFalse(viewModel.state.value.busy)
            assertNull(viewModel.state.value.problem)

            billing.finish(PurchaseUpdate.AlreadyOwned)
            assertEquals(SubscribeProblem.OtherAccount, viewModel.state.value.problem)
            assertTrue(subscriptions.recorded.isEmpty())
        }

    @Test
    fun onStart_purchasesPlayHasntHadAcknowledged_AreSentAgain() =
        runTest {
            billing.unacknowledged = listOf("tok_lost")

            PlanViewModel(PlanStore(user), billing, subscriptions)

            assertEquals(listOf("tok_lost"), subscriptions.recorded)
        }
}

/** Rounds after the trial (#314): readable, nothing to log or delete. */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35])
class ReadOnlyRoundsTest {
    @get:Rule
    val compose = createComposeRule()

    @Test
    fun anEmptyListOffersNoLogRound() {
        compose.setContent {
            GolfProgressTheme {
                CompositionLocalProvider(LocalCanLog provides false, LocalOnline provides true) {
                    RoundsListContent(
                        state = RoundsListState(first = Load.Loaded(Unit)),
                        onRetry = {},
                        onRefresh = {},
                        onLoadMore = {},
                        onOpenRound = {},
                        onLogRound = {},
                        onAskToDelete = {},
                        onConfirmDelete = {},
                        onCancelDelete = {},
                    )
                }
            }
        }

        compose.onNodeWithText("Log your first round").assertDoesNotExist()
    }
}

/** The app after the trial (#314), with Hilt over fakes. */
@HiltAndroidTest
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [35], application = HiltTestApplication::class)
class ReadOnlyAppTest {
    @get:Rule(order = 0)
    val hilt = HiltAndroidRule(this)

    @get:Rule(order = 1)
    val compose = createAndroidComposeRule<HiltTestActivity>()

    private fun tab(text: String) = compose.onNode(hasText(text) and SemanticsMatcher.expectValue(SemanticsProperties.Role, Role.Tab))

    @Before
    fun show() {
        FakeRepositories.reset()
        FakeRepositories.user.me = { Fixtures.user(plan = UserResponse.Plan.ReadOnly, trialEndsAt = now) }
        compose.setContent { GolfProgressTheme { MainScreen() } }
    }

    @Test
    fun theBannerExplains_AndLogRoundIsGone() {
        compose.onNodeWithText("Your free trial has ended. Everything you've logged", substring = true).assertIsDisplayed()
        tab("Home").assertIsDisplayed()
        tab("Log round").assertDoesNotExist()
    }

    @Test
    fun subscribeOpensProfileAtTheSubscription() {
        compose.onNodeWithText("Subscribe").performClick()

        compose.onNode(hasText("Profile") and isHeading()).assertIsDisplayed()
        compose.onNode(hasText("Subscription") and isHeading()).performScrollTo().assertIsDisplayed()
        compose.onNodeWithText("€2.99 a month").performScrollTo().assertIsDisplayed()
    }
}
