import type { DefaultTheme } from "vitepress";

/**
 * The user guide's navigation, shared by the public site (golfprogress.app/help, this
 * folder's config.mts) and the full local site (docs/.vitepress/config.mts), where the
 * guide sits under /guide/. `base` is where the guide starts on that site.
 */
export function guideSidebar(base: string, lang: "en" | "nl"): DefaultTheme.SidebarItem[] {
  const en = lang === "en";
  const page = (text: string, slug: string) => ({ text, link: `${base}${slug}` });
  return [
    {
      text: en ? "Getting started" : "Aan de slag",
      items: [
        page(en ? "Welcome" : "Welkom", ""),
        page(en ? "Your account and first steps" : "Je account en eerste stappen", "getting-started"),
      ],
    },
    {
      text: en ? "Rounds and scores" : "Rondes en scores",
      items: [
        page(en ? "Log a round" : "Een ronde invoeren", "log-a-round"),
        page(en ? "Your fitness score" : "Je fitnessscore", "fitness-score"),
        page(en ? "Micro-wins and your next focus" : "Micro-wins en je volgende focus", "micro-wins-and-next-focus"),
        page(en ? "Reflections" : "Reflecties", "reflections"),
      ],
    },
    {
      text: en ? "Practice and progress" : "Training en voortgang",
      items: [
        page(en ? "Practice" : "Training", "practice"),
        page(en ? "Progress and monthly reviews" : "Voortgang en maandoverzichten", "progress"),
      ],
    },
    {
      text: "Coaching",
      items: [
        page(en ? "Working with your coach" : "Werken met je coach", "coaching"),
        page(en ? "For coaches" : "Voor coaches", "for-coaches"),
      ],
    },
    {
      text: en ? "Account" : "Account",
      items: [
        page(en ? "Subscription and prices" : "Abonnement en prijzen", "subscription"),
        page(en ? "Profile, settings and privacy" : "Profiel, instellingen en privacy", "account"),
        page(en ? "Questions and answers" : "Vragen en antwoorden", "faq"),
      ],
    },
  ];
}

export const guideThemeLabels = {
  en: {
    outline: { label: "On this page" },
    docFooter: { prev: "Previous", next: "Next" },
  },
  nl: {
    outline: { label: "Op deze pagina" },
    docFooter: { prev: "Vorige", next: "Volgende" },
    darkModeSwitchLabel: "Weergave",
    sidebarMenuLabel: "Menu",
    returnToTopLabel: "Terug naar boven",
    langMenuLabel: "Taal",
    lastUpdated: { text: "Bijgewerkt" },
  },
} satisfies Record<string, DefaultTheme.Config>;

export const appUrl = "https://golfprogress.app";

export function guideFooter(lang: "en" | "nl"): DefaultTheme.Footer {
  const en = lang === "en";
  return {
    message:
      `<a href="${appUrl}/privacy">${en ? "Privacy policy" : "Privacybeleid"}</a> · ` +
      `<a href="${appUrl}/terms">${en ? "Terms of use" : "Gebruiksvoorwaarden"}</a> · ` +
      `<a href="mailto:service@golfprogress.app">service@golfprogress.app</a>`,
    copyright: "© Resolit B.V.",
  };
}
