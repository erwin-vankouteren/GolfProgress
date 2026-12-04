import path from "node:path";
import { defineConfig } from "vitepress";
import { withMermaid } from "vitepress-plugin-mermaid";
import { guideFooter, guideSidebar } from "../guide/.vitepress/shared.mts";

/**
 * The full documentation site, run locally with `npm run dev` in docs/: the technical
 * documentation, the user guide (also published at golfprogress.app/help, see
 * guide/.vitepress/config.mts) and the marketing plan. Not deployed anywhere.
 */
const repo = "https://github.com/erwin-vankouteren/GolfProgress/blob/main/";

export default withMermaid(
  defineConfig({
    title: "GolfProgress docs",
    description: "Technical documentation, user guide and marketing for GolfProgress.",
    lang: "en",
    cleanUrls: true,
    lastUpdated: true,
    // The logo is the guide's, so both sites share one copy.
    vite: {
      publicDir: path.resolve(import.meta.dirname, "../guide/public"),
      // On IPv4: by default the dev server can end up on IPv6 only, which some browsers
      // don't try for "localhost".
      server: { host: "127.0.0.1" },
      // Mermaid's fastdom is CommonJS; pre-bundled with mermaid, the dev server can load it
      // (the build doesn't need this).
      optimizeDeps: { include: ["mermaid", "mermaid > fastdom"] },
    },
    head: [["link", { rel: "icon", href: "/logo.svg", type: "image/svg+xml" }]],
    markdown: {
      // The docs link to code and READMEs elsewhere in the repository, and to PDFs: those
      // open on GitHub, as they aren't part of the site.
      config: (md) => {
        md.core.ruler.push("repository-links", (state) => {
          const page = (state.env as { relativePath?: string }).relativePath ?? "";
          for (const token of state.tokens.flatMap((t) => [t, ...(t.children ?? [])])) {
            if (token.type !== "link_open") continue;
            const href = token.attrGet("href");
            if (!href || /^([a-z]+:|#|\/)/i.test(href)) continue;
            const [file, anchor] = href.split("#");
            const inDocs = path.posix.normalize(path.posix.join(path.posix.dirname(page), file));
            if (inDocs.startsWith("../") || inDocs.endsWith(".pdf")) {
              const inRepo = path.posix.normalize(`docs/${inDocs}`);
              token.attrSet("href", repo + inRepo + (anchor ? `#${anchor}` : ""));
              token.attrSet("target", "_blank");
            }
          }
        });
      },
    },
    themeConfig: {
      logo: "/logo.svg",
      search: { provider: "local" },
      nav: [
        { text: "User guide", link: "/guide/" },
        { text: "Technical", link: "/architecture" },
        { text: "Marketing", link: "/marketing/" },
        { text: "Live site", link: "https://golfprogress.app" },
      ],
      sidebar: {
        "/guide/nl/": guideSidebar("/guide/nl/", "nl"),
        "/guide/": [
          { text: "Nederlands", link: "/guide/nl/" },
          ...guideSidebar("/guide/", "en"),
        ],
        "/marketing/": [
          {
            text: "Marketing",
            items: [
              { text: "Campaign plan", link: "/marketing/" },
              { text: "First steps", link: "/marketing/first-steps" },
              { text: "Posts in English", link: "/marketing/posts-en" },
              { text: "Posts in Dutch", link: "/marketing/posts-nl" },
            ],
          },
        ],
        "/": [
          { text: "Overview", link: "/" },
          {
            text: "System",
            items: [
              { text: "Architecture", link: "/architecture" },
              { text: "Deployment and operations", link: "/deployment" },
            ],
          },
          {
            text: "Features",
            items: [
              { text: "Coach access and feedback", link: "/coach-access" },
              { text: "Subscriptions and payments", link: "/payments" },
              { text: "Juniors and belts (planned)", link: "/junior-belts" },
            ],
          },
          {
            text: "Clients",
            items: [
              { text: "UX design", link: "/clients/ux-design" },
              { text: "Wireframes", link: "/clients/wireframes" },
              { text: "Accessibility", link: "/clients/accessibility" },
              { text: "Android release", link: "/clients/android-release" },
              { text: "Play Store listing", link: "/clients/play-store-listing" },
            ],
          },
          {
            text: "Legal",
            items: [
              { text: "Privacy policy", link: "/legal/privacy-policy" },
              { text: "Terms of use", link: "/legal/terms-of-use" },
              { text: "Store declarations", link: "/legal/store-declarations" },
            ],
          },
        ],
      },
      outline: { level: [2, 3] },
      footer: guideFooter("en"),
    },
  }),
);

