import { defineConfig } from "vitepress";
import { appUrl, guideFooter, guideSidebar, guideThemeLabels } from "./shared.mts";

/**
 * The public user guide, at golfprogress.app/help: this folder only, in English and Dutch.
 * The web deploy builds it into the web app's output (`npm run build:public -- --outDir
 * ...`); the full site with the technical docs is docs/.vitepress/config.mts.
 *
 * golfprogress.app's Content-Security-Policy allows no inline scripts, so the site data
 * goes in its own file (metaChunk), there's no dark-mode switch, whose script is inline,
 * and transformHtml drops the one that only shows ⌘ rather than Ctrl in the search
 * button on a Mac. /help/* allows inline styles (clients/web/public/staticwebapp.config.json).
 */
export default defineConfig({
  base: "/help/",
  title: "GolfProgress help",
  description: "How to use GolfProgress: log rounds, understand your fitness score, practise, and work with your coach.",
  appearance: false,
  metaChunk: true,
  lastUpdated: false,
  // Notes for maintainers, such as how the videos are recorded, aren't pages.
  srcExclude: ["**/README.md"],
  transformHtml: (html) => html.replace(/<script id="check-mac-os">.*?<\/script>/, ""),
  head: [["link", { rel: "icon", href: "/favicon.svg", type: "image/svg+xml" }]],
  locales: {
    root: {
      label: "English",
      lang: "en",
      themeConfig: { ...guideThemeLabels.en, sidebar: guideSidebar("/", "en"), footer: guideFooter("en") },
    },
    nl: {
      label: "Nederlands",
      lang: "nl",
      title: "GolfProgress hulp",
      description: "Zo gebruik je GolfProgress: rondes invoeren, je fitnessscore begrijpen, trainen en werken met je coach.",
      themeConfig: {
        ...guideThemeLabels.nl,
        sidebar: guideSidebar("/nl/", "nl"),
        footer: guideFooter("nl"),
        nav: [{ text: "Open GolfProgress", link: appUrl }],
      },
    },
  },
  themeConfig: {
    logo: "/logo.svg",
    nav: [{ text: "Open GolfProgress", link: appUrl }],
    search: {
      provider: "local",
      options: {
        locales: {
          nl: {
            translations: {
              button: { buttonText: "Zoeken", buttonAriaLabel: "Zoeken" },
              modal: {
                noResultsText: "Geen resultaten voor",
                resetButtonTitle: "Wissen",
                footer: { selectText: "kiezen", navigateText: "bladeren", closeText: "sluiten" },
              },
            },
          },
        },
      },
    },
  },
});
