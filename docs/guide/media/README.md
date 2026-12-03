# The user guide's videos

Short silent clips of the web app, with captions, one per guide page that shows a task:

| Clip | On the page |
|---|---|
| `getting-started` | Your account and first steps |
| `log-a-round` | Log a round |
| `fitness-score` | Your fitness score |
| `reflection` | Reflections |
| `practice` | Practice |
| `progress` | Progress and monthly reviews |

Each is in English (`.en.webm`) and Dutch (`.nl.webm`). The pages embed them with
`<video src="./media/…">`, and the build gives them hashed names.

## Recording them again

After a change to a screen that a clip shows, record it again:

```powershell
cd docs
npm install
npx playwright install chromium            # once
npm run record:videos                      # every clip, both languages
npm run record:videos -- log-a-round nl    # or only some clips and languages
```

[`record.mjs`](record.mjs) runs against **staging** (`GP_WEB` and `GP_API` change that).
For each language it creates a demo golfer through the API with a few weeks of rounds,
practice and reflections, signs in behind the clip's title card, plays the clip with a
visible pointer and captions, and deletes the demo accounts at the end (it waits out the
API's sign-in limit if it has to). The buttons it clicks are found by the app's own
labels, read from `clients/web/src/i18n`, so a renamed button only needs a new
recording, not a change here. A clip that fails stops the run: fix the step in
`record.mjs` and record that clip again.

The captions are in `record.mjs` too, per clip and language. Check a new recording by
playing it before committing it: each clip is 1.5–3 MB.

**Safari:** WebM plays in Safari 17.4 and later (macOS and iOS). Older Safari shows the
player without playing it; the text on each page describes the same steps.
