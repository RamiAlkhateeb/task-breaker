# NxtTask

NxtTask turns an idea into a short list of clear tasks and plans them across your days. Type what you want to get done, and the AI breaks it into steps, spreads them over a week or up to a deadline, and shows them on a Today list and a week strip. A planning assistant can talk a week through with you and propose dated tasks, which it adds only after you agree. Tasks can repeat on chosen days, and the app works in English and Arabic.

**Live demo:** https://task-breaker.pages.dev/

It is a Blazor WebAssembly app that runs entirely in the browser. Projects, tasks and settings are kept in the browser's local storage, so it works offline and without an account. Signing in is optional and syncs your data between devices.

(The code still uses the original working name: the projects are `IdeaSplit.*`.)

## How it works

- **AI.** With your own Gemini API key (Settings), requests go straight from the browser to Gemini. Signed-in users without a key get a small daily allowance through the site's built-in AI (see below).
- **Sync.** Optional email sign-in (Settings > Account & sync) syncs projects, tasks and repeating tasks through Supabase. Local changes are uploaded, then changes are downloaded and merged, and the latest edit wins. Supabase Realtime pushes another device's changes within seconds. The code is in `IdeaSplit.Shared/Sync`.
- **Shared UI.** Settings, the AI chat, theme and logos come from the `Nxt.UI` git submodule in `lib/Nxt.UI`.

| Folder | What's in it |
| --- | --- |
| `IdeaSplit.Web` | The Blazor WebAssembly app (pages, components, `wwwroot`) |
| `IdeaSplit.Shared` | Models, the local store, the Gemini prompts and Supabase sync |
| `IdeaSplit.Tests` | xUnit tests |
| `functions/api/ai.js` | Cloudflare Pages Function behind the built-in AI |
| `tests/functions` | Node tests for that function |
| `supabase/migrations` | The Supabase schema the app expects |
| `d1/migrations` | The D1 table for the built-in AI's daily limit |

## Run locally

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Node 22.13 or later is only needed to run the function tests.

```bash
git clone --recurse-submodules https://github.com/RamiAlkhateeb/task-breaker.git
cd task-breaker
# already cloned without submodules? run: git submodule update --init

dotnet run --project IdeaSplit.Web
```

Open http://localhost:5080 and add a Gemini API key in Settings to use the AI. Local runs have no Supabase settings, so the Account section is hidden and everything stays on your device. The built-in AI needs Cloudflare and is not available locally.

To try sign-in and sync locally, create `IdeaSplit.Web/wwwroot/appsettings.json` (it is git-ignored) with your Supabase project's public values:

```json
{ "Supabase": { "Url": "https://<project>.supabase.co", "PublishableKey": "<publishable key>" } }
```

### Tests

```bash
dotnet test IdeaSplit.Tests
node --test tests/functions/*.test.mjs
```

## Deployment

`.github/workflows/deploy.yml` runs on every push to `main`. It runs the tests, writes `wwwroot/appsettings.json` from the `SUPABASE_URL` and `SUPABASE_PUBLISHABLE_KEY` environment variables, publishes the app and deploys `publish/wwwroot` (with `functions/`) to the Cloudflare Pages project `task-breaker`. The Supabase values are public by design: row-level security protects the data.

To publish by hand: `dotnet publish IdeaSplit.Web -c Release -o publish`, then deploy `publish/wwwroot` to any static host. Only the Cloudflare Pages host runs the built-in AI. On a GitHub Pages project site, change `<base href="/">` in `wwwroot/index.html` to the repository path.

### Supabase

`supabase/migrations/20261126000000_init.sql` holds the schema the sync code expects: the `projects`, `tasks` and `routines` tables, row-level security that limits each user to their own rows (`user_id = auth.uid()` for select, insert, update and delete), the `delete_my_account` function used by Settings, and the tables' Realtime publication.

This file was written from the app's code, not exported from the live project. **Compare it with the live Supabase project before relying on it**, for example with `supabase db diff` against a linked project, and reconcile any differences. Don't apply it blindly to a database that already has data.

### Built-in AI (no Gemini key)

Signed-in users without a Gemini key get AI through `functions/api/ai.js`. It runs Cloudflare Workers AI and allows each user 20 requests a day. The count is kept in Cloudflare D1, and checking and incrementing it is a single SQL statement, so requests sent at the same time can't go over the limit. A failed request gives its count back.

Set it up once in the Cloudflare dashboard:

1. Create a D1 database (Storage & Databases > D1), for example `nxttask-ai-usage`.
2. In the Pages project, under Settings > Bindings, add:
   - **Workers AI**, variable name `AI`
   - **D1 database**, variable name `AI_USAGE`, pointing at that database
3. Optionally create the table yourself: `npx wrangler d1 execute nxttask-ai-usage --remote --file=d1/migrations/0001_ai_usage.sql`. The function also creates it on first use.
4. Redeploy. Bindings take effect from the next deployment.

The old `AI_LIMITS` KV binding is no longer used and can be removed. There's no `wrangler.toml` on purpose: for Pages, that file would replace the dashboard bindings and would have to hold the real D1 database id.

Optional environment variables: `AI_MODEL` (tried first; the default is Llama 3.3 70B, then Llama 3.1 8B) and `AI_DAILY_LIMIT` (default 20).

The Cloudflare account's free Workers AI allowance is shared with its other apps, such as the Makdous photo worker. When it runs out for the day, the function answers 429 `daily_allowance`.

## License

[MIT](LICENSE) © 2026 Rami Alkhateeb
