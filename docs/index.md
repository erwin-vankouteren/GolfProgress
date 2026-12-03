---
layout: home
hero:
  name: GolfProgress
  text: Documentation
  tagline: Everything about GolfProgress in one place. The user guide is also public, at golfprogress.app/help.
  image:
    src: /logo.svg
    alt: GolfProgress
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
  - title: User guide
    details: For golfers and coaches, in English and Dutch, with short videos. Published at golfprogress.app/help.
    link: /guide/
  - title: Architecture
    details: One API, three clients, the scoring rules and the decisions behind them.
    link: /architecture
  - title: Deployment and operations
    details: Azure environments, secrets, deploys, costs, restoring the database.
    link: /deployment
  - title: Coaching
    details: Invitations, what a coach sees, feedback threads, practice goals and digests.
    link: /coach-access
  - title: Subscriptions and payments
    details: The trial, plans, Stripe and Google Play, and what each state allows.
    link: /payments
  - title: Marketing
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
