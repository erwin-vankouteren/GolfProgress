/**
 * The user guide, published with the web app at /help (docs/guide), in English and Dutch.
 * A plain link, not a route: the guide is its own static site.
 */
export const helpUrl = (locale: string) => (locale.toLowerCase().startsWith("nl") ? "/help/nl/" : "/help/");
