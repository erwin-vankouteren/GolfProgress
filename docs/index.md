---
layout: home
hero:
  name: GolfProgress
  text: Documentation
  tagline: Everything about GolfProgress in one place. The user guide is also public, at golfprogress.app/help.
  image:
    src: /screens/dashboard.en.jpg
    alt: The GolfProgress home screen
  actions:
    - theme: brand
      text: User guide
      link: /guide/
    - theme: alt
      text: Architecture
      link: /architecture
    - theme: alt
      text: Marketing
      link: /marketing/
features:
  - icon: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 19.5A2.5 2.5 0 0 1 6.5 17H20V3H6.5A2.5 2.5 0 0 0 4 5.5Z"/><path d="M4 19.5A2.5 2.5 0 0 0 6.5 22H20v-5"/></svg>'
    title: User guide
    details: For golfers and coaches, in English and Dutch, with short videos. Published at golfprogress.app/help.
    link: /guide/
  - icon: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="m12 3 9 5-9 5-9-5Z"/><path d="m3 13 9 5 9-5"/></svg>'
    title: Architecture
    details: One API, three clients, the scoring rules and the decisions behind them.
    link: /architecture
  - icon: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M7 18a5 5 0 1 1 1-9.9A6 6 0 0 1 19.5 10 4 4 0 0 1 18 18Z"/></svg>'
    title: Deployment and operations
    details: Azure environments, secrets, deploys, costs, restoring the database.
    link: /deployment
  - icon: '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="9" cy="8" r="3.5"/><path d="M2.5 20a6.5 6.5 0 0 1 13 0"/><path d="M16 4.5a3.5 3.5 0 0 1 0 7M18 14a6.5 6.5 0 0 1 3.5 6"/></svg>'
    title: Coaching
    details: Invitations, what a coach sees, feedback threads, practice goals and digests.
    link: /coach-access
  - icon: '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2.5" y="5" width="19" height="14" rx="2"/><path d="M2.5 10h19M6 15h4"/></svg>'
    title: Subscriptions and payments
    details: The trial, plans, Stripe and Google Play, and what each state allows.
    link: /payments
  - icon: '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M3 10v4h4l7 5V5L7 10Z"/><path d="M17.5 8.5a5 5 0 0 1 0 7"/></svg>'
    title: Marketing
    details: The launch campaign, with ready-to-post messages for Instagram, LinkedIn and X.
    link: /marketing/
---

## Running this site

```powershell
cd docs
npm install
npm run dev            # everything, at http://localhost:5173
npm run dev:public     # only the public user guide, as on golfprogress.app/help
```

`npm run build` and `npm run build:public` check that every link between pages works.
The web deploy builds the public guide into the web app, at `/help`
([`deployment.md` → "Web app"](deployment.md#web-app)). The guide's videos are recorded
by a script: see [`guide/media/README.md`](guide/media/README.md).
