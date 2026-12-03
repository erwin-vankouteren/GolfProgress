// Records the user guide's videos from the real web app: `npm run record:videos` in docs/.
//
// For each clip and language it creates a demo account on the API with a few weeks of
// rounds, practice and reflections, signs in behind a title card, plays the clip with
// captions and a visible pointer, and saves guide/media/<clip>.<lang>.webm. The demo
// accounts are deleted afterwards. See README.md next to this file.
//
//   npm run record:videos                     every clip, English and Dutch, on staging
//   npm run record:videos -- log-a-round nl   only those clips and/or languages
//
// GP_WEB and GP_API point it at another environment (default: staging).
import { randomBytes } from "node:crypto";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { chromium } from "playwright";

const WEB = process.env.GP_WEB ?? "https://staging.genics.nl";
const API = process.env.GP_API ?? "https://api.staging.genics.nl";
const here = import.meta.dirname;
const size = { width: 1180, height: 720 };

// ------------------------------------------------------------------ the app's own labels

/** The web app's messages by id, in English and Dutch, so the clips click what users see. */
function loadLabels() {
  const web = path.resolve(here, "../../../clients/web/src/i18n");
  const en = {};
  for (const m of readFileSync(path.join(web, "messages.ts"), "utf8").matchAll(/id: "([^"]+)",\s*defaultMessage:\s*"([^"]*)"/g))
    en[m[1]] = m[2];
  const nl = {};
  for (const m of readFileSync(path.join(web, "nl.ts"), "utf8").matchAll(/^\s*"([^"]+)":\s*"([^"]*)",?$/gm)) nl[m[1]] = m[2];
  return { en, nl };
}
const labels = loadLabels();
const label = (lang, id, values = {}) => {
  const text = labels[lang][id] ?? labels.en[id];
  if (text === undefined) throw new Error(`No message ${id}`);
  return text.replace(/\{(\w+)\}/g, (_, k) => String(values[k] ?? `{${k}}`));
};

// ------------------------------------------------------------------ captions

const captions = {
  "getting-started": {
    en: ["Create your account", "Your name, email address and a password", "Three quick questions", "Ready for your first round"],
    nl: ["Maak je account aan", "Je naam, e-mailadres en een wachtwoord", "Drie korte vragen", "Klaar voor je eerste ronde"],
  },
  "log-a-round": {
    en: ["Log a round", "Only strokes are required", "The other stats are optional", "Save, and see your fitness score", "Open a part to see why it scored that"],
    nl: ["Een ronde invoeren", "Alleen slagen is verplicht", "De andere statistieken zijn niet verplicht", "Opslaan, en je fitnessscore zien", "Open een onderdeel om te zien waarom het zo scoorde"],
  },
  "fitness-score": {
    en: ["Your fitness score", "Four parts, each up to 25 points", "Micro-wins: what went well", "Your next focus"],
    nl: ["Je fitnessscore", "Vier onderdelen, elk tot 25 punten", "Micro-wins: wat er goed ging", "Je volgende focus"],
  },
  reflection: {
    en: ["Reflect on a round", "How it felt, and what worked", "One change for next time", "Worth 10 Habits points"],
    nl: ["Reflecteren op een ronde", "Hoe het voelde, en wat werkte", "Eén ding om volgende keer anders te doen", "Goed voor 10 punten voor Gewoontes"],
  },
  practice: {
    en: ["Log your practice", "Type, duration and what you worked on", "Practice counts towards your Habits score"],
    nl: ["Je training invoeren", "Soort, duur en waar je aan werkte", "Training telt mee voor je Gewoontes-score"],
  },
  progress: {
    en: ["Your progress", "Every round over time", "Your monthly trend and baseline", "A review of your month"],
    nl: ["Je voortgang", "Elke ronde door de tijd", "Je trend per maand en je basislijn", "Een overzicht van je maand"],
  },
};

// Runs in the page before its own scripts: a title card, a caption bar and a pointer,
// styled through the DOM (the app's Content-Security-Policy refuses inline style attributes).
function overlay({ title }) {
  const style = (el, css) => Object.assign(el.style, css);
  const build = () => {
    if (document.getElementById("gp-overlay")) return;
    const root = document.createElement("div");
    root.id = "gp-overlay";
    style(root, { position: "fixed", inset: "0", pointerEvents: "none", zIndex: "2147483647", fontFamily: "system-ui, sans-serif" });
    const card = document.createElement("div");
    style(card, {
      position: "absolute", inset: "0", background: "#1F6F43", color: "white", display: "flex",
      alignItems: "center", justifyContent: "center", fontSize: "44px", fontWeight: "700", transition: "opacity 0.6s",
    });
    card.textContent = title;
    if (sessionStorage.getItem("gp-card-done")) card.style.display = "none";
    const caption = document.createElement("div");
    style(caption, {
      position: "absolute", left: "50%", bottom: "28px", transform: "translateX(-50%)", background: "rgba(11,61,33,0.92)",
      color: "white", padding: "12px 22px", borderRadius: "12px", fontSize: "22px", fontWeight: "600",
      opacity: "0", transition: "opacity 0.3s", whiteSpace: "nowrap",
    });
    const pointer = document.createElement("div");
    style(pointer, {
      position: "absolute", width: "22px", height: "22px", marginLeft: "-11px", marginTop: "-11px", borderRadius: "50%",
      background: "rgba(31,111,67,0.35)", border: "2px solid #1F6F43", left: "-50px", top: "-50px", transition: "transform 0.15s",
    });
    root.append(card, caption, pointer);
    document.documentElement.append(root);
    addEventListener("mousemove", (e) => style(pointer, { left: `${e.clientX}px`, top: `${e.clientY}px` }), true);
    addEventListener("mousedown", () => style(pointer, { transform: "scale(0.7)" }), true);
    addEventListener("mouseup", () => style(pointer, { transform: "scale(1)" }), true);
    window.__gp = {
      hideCard: () => {
        sessionStorage.setItem("gp-card-done", "1");
        card.style.opacity = "0";
        setTimeout(() => (card.style.display = "none"), 700);
      },
      caption: (text) => {
        caption.style.opacity = text ? "1" : "0";
        if (text) caption.textContent = text;
      },
    };
  };
  if (document.documentElement) build();
  else addEventListener("DOMContentLoaded", build);
}

// ------------------------------------------------------------------ the API, for demo data

async function api(pathname, { method = "GET", body, token } = {}) {
  const response = await fetch(API + pathname, {
    method,
    headers: { "Content-Type": "application/json", ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  if (!response.ok) throw new Error(`${method} ${pathname}: ${response.status} ${await response.text()}`);
  return response.status === 204 ? null : response.json().catch(() => null);
}

const day = (daysAgo) => new Date(Date.now() - daysAgo * 864e5).toISOString().slice(0, 10);

function newCredentials(lang) {
  const id = randomBytes(4).toString("hex");
  return {
    email: `guide-video-${id}@example.com`,
    password: `Guide-${randomBytes(9).toString("base64url")}`,
    displayName: lang === "nl" ? "Sanne" : "Sam",
  };
}

/** A golfer a few weeks in: rounds that slowly get better, practice, two reflections. */
async function createDemoGolfer(lang) {
  const account = newCredentials(lang);
  const { token } = await api("/auth/register", { method: "POST", body: account });
  await api("/me", {
    method: "PATCH",
    token,
    body: {
      units: "Metric", trackingMode: "Detailed", goalFocus: ["Putting", "Penalties"], timezone: "Europe/Amsterdam",
      language: lang === "nl" ? "Dutch" : "English", handicapIndex: 18.4, typical18Score: 92,
      emailFeedbackDigest: false, emailCoachDigest: false,
    },
  });
  const course = lang === "nl" ? "De Hoge Duinen" : "Heather Hills";
  const rounds = [
    [44, 95, 36, 3, 5, 3, 3, 4], [37, 93, 35, 2, 6, 4, 2, 4], [31, 94, 34, 3, 5, 4, 2, 3],
    [24, 91, 34, 2, 7, 5, 2, 3], [17, 92, 33, 1, 6, 4, 2, 3], [10, 89, 33, 1, 7, 5, 1, 2],
    [5, 90, 32, 2, 8, 6, 1, 2],
  ];
  const ids = [];
  for (const [ago, strokes, putts, penalties, fairways, gir, threePutts, blowUps] of rounds) {
    const round = await api("/me/rounds", {
      method: "POST",
      token,
      body: {
        playedAt: day(ago), holes: 18, courseName: course, teeName: lang === "nl" ? "Geel" : "Yellow",
        totalStrokes: strokes, totalPutts: putts, penalties, fairwaysHit: fairways, gir, threePutts, blowUpHoles: blowUps,
      },
    });
    ids.push(round.roundId ?? round.id);
  }
  const practice = [
    [40, "Range", 60], [33, "Putting", 30], [26, "ShortGame", 45], [20, "Putting", 40], [13, "Range", 50], [6, "Putting", 30],
  ];
  for (const [ago, sessionType, durationMinutes] of practice)
    await api("/me/practice-sessions", { method: "POST", token, body: { practicedAt: day(ago), sessionType, durationMinutes } });
  for (const id of ids.slice(-3, -1))
    await api(`/rounds/${id}/reflections`, {
      method: "POST",
      token,
      body: lang === "nl"
        ? { focusRating: 4, moodRating: 4, whatWorked: "Rustig tempo op de afslag", oneChangeNext: "Meer tijd nemen voor lange putts" }
        : { focusRating: 4, moodRating: 4, whatWorked: "Calm tempo off the tee", oneChangeNext: "Take more time over long putts" },
    });
  return { ...account, token };
}

/** Deletes a demo account, signing in again if need be, and waiting out the API's sign-in limit. */
async function deleteAccount({ email, password, token }) {
  for (let attempt = 1; ; attempt++) {
    try {
      if (token) return await api("/me", { method: "DELETE", token, body: { password } });
    } catch {
      // An expired token: sign in again below.
    }
    try {
      ({ token } = await api("/auth/login", { method: "POST", body: { email, password } }));
      return await api("/me", { method: "DELETE", token, body: { password } });
    } catch (error) {
      if (attempt === 5 || !String(error.message).includes(": 429")) throw error;
      await new Promise((resolve) => setTimeout(resolve, 20_000));
    }
  }
}

// ------------------------------------------------------------------ recording

async function record(browser, clip, lang, account, play) {
  const dir = mkdtempSync(path.join(tmpdir(), "gp-video-"));
  const context = await browser.newContext({
    viewport: size,
    deviceScaleFactor: 1,
    locale: lang === "nl" ? "nl-NL" : "en-GB",
    timezoneId: "Europe/Amsterdam",
    recordVideo: { dir, size },
  });
  await context.addInitScript(overlay, { title: captions[clip][lang][0] });
  const page = await context.newPage();
  const say = async (n, ms = 1600) => {
    await page.evaluate((text) => window.__gp.caption(text), captions[clip][lang][n]);
    await page.waitForTimeout(ms);
  };
  /** Moves the pointer to the element, so viewers can follow, then clicks it. */
  const click = async (locator) => {
    await locator.scrollIntoViewIfNeeded();
    const box = await locator.boundingBox();
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2, { steps: 18 });
    await page.waitForTimeout(250);
    await locator.click();
    await page.waitForTimeout(350);
  };
  const type = async (locator, text) => {
    await click(locator);
    await locator.fill("");
    await locator.pressSequentially(String(text), { delay: 55 });
    await page.waitForTimeout(200);
  };
  const t = (id, values) => label(lang, id, values);

  if (account) {
    await page.goto(`${WEB}/sign-in`);
    await page.getByLabel(t("auth.email"), { exact: true }).fill(account.email);
    await page.getByLabel(t("auth.password"), { exact: true }).fill(account.password);
    await page.getByRole("button", { name: t("auth.signIn") }).click();
    await page.getByRole("heading", { level: 1, name: t("section.home") }).waitFor({ timeout: 60_000 });
    await page.waitForTimeout(1200);
  } else {
    await page.goto(`${WEB}/welcome`);
    await page.waitForTimeout(1800);
  }
  await page.evaluate(() => window.__gp.hideCard());
  await page.waitForTimeout(900);

  await play({ page, say, click, type, t });

  await page.evaluate(() => window.__gp.caption(""));
  await page.waitForTimeout(800);
  const video = page.video();
  await context.close();
  const out = path.join(here, `${clip}.${lang}.webm`);
  await video.saveAs(out);
  rmSync(dir, { recursive: true, force: true });
  console.log(`saved ${path.relative(process.cwd(), out)}`);
}

// ------------------------------------------------------------------ the clips

const clips = {
  "getting-started": {
    demoGolfer: false,
    async play({ page, say, click, type, t }, lang, created) {
      await click(page.getByRole("link", { name: t("auth.createAccount") }));
      await say(1, 600);
      await type(page.getByLabel(t("auth.email"), { exact: true }), created.email);
      await type(page.getByLabel(t("auth.name"), { exact: true }), created.displayName);
      await type(page.getByLabel(t("auth.password"), { exact: true }), created.password);
      await click(page.getByRole("button", { name: t("auth.createAccount") }));
      await page.getByRole("heading", { name: t("onboarding.units") }).waitFor({ timeout: 60_000 });
      await say(2, 900);
      await click(page.getByRole("radio", { name: t("profile.unitsMetric") }));
      await click(page.getByRole("button", { name: t("onboarding.next") }));
      await click(page.getByRole("radio", { name: new RegExp(`^${t("profile.trackingBalanced")}`) }));
      await click(page.getByRole("button", { name: t("onboarding.next") }));
      await click(page.getByRole("checkbox", { name: t("goal.putting") }));
      await click(page.getByRole("checkbox", { name: t("goal.penalties") }));
      await click(page.getByRole("button", { name: t("onboarding.finish") }));
      await page.waitForTimeout(1500);
      await say(3, 2200);
    },
  },

  "log-a-round": {
    demoGolfer: true,
    async play({ page, say, click, type, t }) {
      await say(0, 900);
      await click(page.getByRole("banner").getByRole("link", { name: t("nav.logRound") }));
      const form = page.getByRole("dialog");
      await form.waitFor();
      await type(form.getByLabel(t("round.course"), { exact: true }), page.__lang === "nl" ? "De Hoge Duinen" : "Heather Hills");
      await say(1, 300);
      await type(form.getByLabel(t("round.strokes"), { exact: true }), 87);
      await say(2, 300);
      await type(form.getByLabel(t("round.putts"), { exact: true }), 31);
      await type(form.getByLabel(t("round.penalties"), { exact: true }), 1);
      await type(form.getByLabel(t("round.fairways"), { exact: true }), 8);
      await type(form.getByLabel(t("round.greens"), { exact: true }), 6);
      await type(form.getByLabel(t("round.threePutts"), { exact: true }), 0);
      await type(form.getByLabel(t("round.blowUpHoles"), { exact: true }), 2);
      await say(3, 300);
      await click(form.getByRole("button", { name: t("common.save") }));
      await page.locator(".pillar-details").first().waitFor({ timeout: 60_000 });
      await page.waitForTimeout(1800);
      await say(4, 300);
      await click(page.locator(".pillar-details summary").nth(1));
      await page.waitForTimeout(2200);
    },
  },

  "fitness-score": {
    demoGolfer: true,
    async play({ page, say, click }) {
      await click(page.getByRole("navigation").getByRole("link", { name: label(page.__lang, "section.rounds") }));
      await click(page.locator("main a[href*='/rounds/']").first());
      await page.locator(".pillar-details").first().waitFor({ timeout: 60_000 });
      await say(0, 1800);
      await say(1, 300);
      for (let i = 0; i < 4; i++) {
        await click(page.locator(".pillar-details summary").nth(i));
        await page.waitForTimeout(1300);
      }
      await say(2, 300);
      await page.mouse.wheel(0, 500);
      await page.waitForTimeout(1800);
      await say(3, 300);
      await page.mouse.wheel(0, 400);
      await page.waitForTimeout(2200);
    },
  },

  reflection: {
    demoGolfer: true,
    async play({ page, say, click, type, t }) {
      await click(page.getByRole("navigation").getByRole("link", { name: t("section.rounds") }));
      await click(page.locator("main a[href*='/rounds/']").first());
      await say(0, 600);
      await click(page.getByRole("button", { name: t("reflection.add") }));
      await say(1, 300);
      await click(page.getByRole("group", { name: t("reflection.focus"), exact: true }).getByRole("radio").nth(3));
      await click(page.getByRole("group", { name: t("reflection.mood"), exact: true }).getByRole("radio").nth(4));
      await type(page.getByLabel(t("reflection.whatWorked"), { exact: true }), page.__lang === "nl" ? "Mijn routine op de green" : "My routine on the greens");
      await say(2, 300);
      await type(page.getByLabel(t("reflection.oneChange"), { exact: true }), page.__lang === "nl" ? "Rustiger op de laatste holes" : "Stay patient on the last holes");
      await click(page.getByRole("button", { name: t("reflection.save") }));
      await page.waitForTimeout(1200);
      await say(3, 2200);
    },
  },

  practice: {
    demoGolfer: true,
    async play({ page, say, click, type, t }) {
      await click(page.getByRole("navigation").getByRole("link", { name: t("section.practice") }));
      await say(0, 900);
      await click(page.getByRole("link", { name: t("practice.log") }).first());
      await say(1, 300);
      await page.getByLabel(t("practice.type"), { exact: true }).selectOption("Putting");
      await page.waitForTimeout(600);
      await type(page.getByLabel(t("practice.duration"), { exact: true }), 45);
      await type(page.getByLabel(t("practice.venue"), { exact: true }), page.__lang === "nl" ? "Oefengreen" : "Practice green");
      await type(page.getByLabel(t("practice.goal"), { exact: true }), page.__lang === "nl" ? "Lange putts tot binnen 1 meter" : "Lag putts inside 1 metre");
      await click(page.getByRole("button", { name: t("common.save") }));
      await page.waitForTimeout(1500);
      await say(2, 2200);
    },
  },

  progress: {
    demoGolfer: true,
    async play({ page, say, click, t }) {
      await click(page.getByRole("navigation").getByRole("link", { name: t("section.progress") }));
      await say(0, 1200);
      await say(1, 2000);
      await page.mouse.wheel(0, 550);
      await say(2, 2200);
      const create = page.getByRole("button", { name: t("progress.createReview") });
      await create.scrollIntoViewIfNeeded();
      await say(3, 300);
      await click(create);
      await page.waitForTimeout(2500);
      await page.mouse.wheel(0, 400);
      await page.waitForTimeout(2200);
    },
  },
};

// ------------------------------------------------------------------ main

const args = process.argv.slice(2);
const langs = args.filter((a) => a === "en" || a === "nl");
const chosen = args.filter((a) => a in clips);
const browser = await chromium.launch();
const cleanup = [];
try {
  for (const lang of langs.length ? langs : ["en", "nl"]) {
    let golfer;
    for (const name of chosen.length ? chosen : Object.keys(clips)) {
      const clip = clips[name];
      let created;
      if (clip.demoGolfer) golfer ??= await createDemoGolfer(lang).then((g) => (cleanup.push(g), g));
      else cleanup.push((created = newCredentials(lang)));
      await record(browser, name, lang, clip.demoGolfer ? golfer : null, (h) => {
        h.page.__lang = lang;
        return clip.play(h, lang, created);
      });
    }
  }
} finally {
  await browser.close();
  for (const account of cleanup)
    await deleteAccount(account).catch((e) => console.warn(`Couldn't delete ${account.email}: ${e.message}`));
}
