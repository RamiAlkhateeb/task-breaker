# NxtTask (IdeaSplit)

IdeaSplit is a client-side Blazor WebAssembly app. Projects, settings, and API keys are stored in the browser's local storage, so the app works offline and without an account.

Optional sign-in (Settings → Account & sync) syncs projects between devices through Supabase: email sign-in, plus `projects` and `tasks` tables protected by row-level security. The deploy workflow writes the project's public URL and publishable key into `wwwroot/appsettings.json` from the `SUPABASE_URL` and `SUPABASE_PUBLISHABLE_KEY` environment variables. Without that file the Account section is hidden. Sync is in `IdeaSplit.Shared/Sync`: local changes are uploaded, then everything is downloaded and merged, with the latest edit winning.

`IdeaSplit.Shared` contains reusable models, the browser project-store contract, and the Gemini service. A future MAUI Blazor Hybrid app can reference it and provide platform-specific storage implementations.

## Run locally

Install the .NET 8 SDK, then run:

```bash
dotnet restore
dotnet run --project IdeaSplit.Web
```

Open the URL shown in the console. Add a Gemini API key in Settings before creating a project.

## Static deployment

Publishing produces static files under `IdeaSplit.Web/bin/Release/net10.0/publish/wwwroot`:

```bash
dotnet publish IdeaSplit.Web -c Release
```

Deploy that `wwwroot` folder to GitHub Pages, Cloudflare Pages, Netlify, or any other static host. For GitHub Pages project sites, update the `<base href="/">` value in `IdeaSplit.Web/wwwroot/index.html` to include the repository path (for example, `/IdeaSplit/`).

Shared UI (settings, AI chat, theme, logos) comes from the `Nxt.UI` submodule in `lib/Nxt.UI`. Clone with `git clone --recurse-submodules`, or run `git submodule update --init` after cloning.

## Built-in AI (no Gemini key)

Signed-in users without a Gemini key get AI through `functions/api/ai.js`, a Cloudflare Pages Function deployed with the site. It runs Cloudflare Workers AI and allows each user 20 requests a day. In the Pages project (Settings → Bindings) add:

- **Workers AI**, variable name `AI`
- **KV namespace**, variable name `AI_LIMITS` (create one first under Storage & Databases → KV)

Optional environment variables: `AI_MODEL` (tried first; by default Llama 3.3 70B, then Llama 3.1 8B) and `AI_DAILY_LIMIT` (default 20). Bindings apply from the next deployment.

The Cloudflare account's free Workers AI allowance is shared with its other apps (such as the Makdous photo worker); when it runs out for the day, the function answers 429 `daily_allowance`. Tests: `node --test tests/functions/*.test.mjs`.

## Task notes

Notes on a task sync through a `notes` column on `public.tasks`. Until it exists, notes stay on the device that wrote them and everything else syncs as usual. Add it once in the Supabase SQL Editor:

```sql
alter table public.tasks add column if not exists notes text;
```

## Sign-in protection (Cloudflare Turnstile)

Sign-in, sign-up and password reset can show Cloudflare Turnstile's "are you human" check, so bots can't create accounts and use up the built-in AI.

1. Cloudflare dashboard → Turnstile → Add widget, with the site's hostname (e.g. `task-breaker.pages.dev`). Copy the **site key** and **secret key**.
2. GitHub → Settings → Environments → Task-Breaker-Environment → Variables: add `TURNSTILE_SITE_KEY` (the site key; public by design). Deploy.
3. Then Supabase → Authentication → Attack Protection: enable CAPTCHA protection, provider Turnstile, with the **secret key**.

Do step 3 only after a deploy that has the site key: once Supabase requires the check, sign-in without it fails. `/api/ai` also caps each network address at 60 requests a day across accounts (`AI_NETWORK_DAILY_LIMIT`).

