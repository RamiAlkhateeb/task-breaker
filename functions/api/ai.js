// POST /api/ai: AI for signed-in NxtTask users who have no Gemini key, through Cloudflare Workers AI.
//
// Body: { prompt, schema }, where schema is the Gemini response_schema the app already builds.
// Answers { result: <JSON matching the schema> }, or { error } with 401 (sign in), 429 (daily limit),
// 400 (bad request) or 502/503.
//
// Pages project bindings (Settings > Bindings): Workers AI as "AI", and a D1 database as "AI_USAGE" for the
// per-user daily count (table in d1/migrations/; it is also created on first use).
// Optional variables: AI_MODEL (tried first), AI_DAILY_LIMIT.
//
// The Cloudflare account's free Workers AI allowance is shared with its other apps (e.g. the Makdous photo
// worker); once it is used up for the day every model fails with error 4006, answered here as 429 "daily_allowance".

// The larger model writes better plans; the small one is the fallback (same pair as the Makdous worker).
const DEFAULT_MODELS = ["@cf/meta/llama-3.3-70b-instruct-fp8-fast", "@cf/meta/llama-3.1-8b-instruct"];
const DEFAULT_DAILY_LIMIT = 20;
const MAX_PROMPT_CHARS = 16000;
const SYSTEM_PROMPT =
    "You are the planning assistant of a to-do app. Answer only with JSON that matches the given schema. " +
    "Write all user-facing text in the same language as the user's own text.";

export async function onRequestPost({ request, env }) {
    if (!env.AI || !env.AI_USAGE) return reply(503, { error: "The built-in AI isn't set up for this site yet." });

    const token = (request.headers.get("Authorization") || "").replace(/^Bearer\s+/i, "").trim();
    const user = token ? await signedInUser(token, request, env) : null;
    if (!user) return reply(401, { error: "Sign in to use the built-in AI." });

    let body;
    try { body = await request.json(); } catch { return reply(400, { error: "Invalid request." }); }
    const prompt = typeof body?.prompt === "string" ? body.prompt : "";
    if (!prompt.trim() || prompt.length > MAX_PROMPT_CHARS) return reply(400, { error: "The request is empty or too long." });
    const schema = toJsonSchema(body.schema);
    if (!schema) return reply(400, { error: "Invalid schema." });

    // Count the request before running it, in one atomic D1 statement (increment only while under the limit),
    // so parallel requests can't slip past the limit. A failed request gives its count back.
    const limit = Number(env.AI_DAILY_LIMIT) || DEFAULT_DAILY_LIMIT;
    const day = new Date().toISOString().slice(0, 10);
    let used;
    try { used = await takeOne(env.AI_USAGE, user.id, day, limit); }
    catch { return reply(503, { error: "The built-in AI can't count requests right now. Try again later." }); }
    if (used === null) return reply(429, { error: `Daily limit of ${limit} reached.` });

    const models = env.AI_MODEL ? [env.AI_MODEL, ...DEFAULT_MODELS.filter(model => model !== env.AI_MODEL)] : DEFAULT_MODELS;
    const messages = [
        { role: "system", content: `${SYSTEM_PROMPT} The JSON must match this JSON Schema: ${JSON.stringify(schema)}` },
        { role: "user", content: prompt }
    ];
    let lastError = "no answer";
    for (const model of models) {
        // JSON mode first; models that don't support it are asked plainly and the JSON is read from the text.
        for (const jsonMode of [true, false]) {
            try {
                const answer = await env.AI.run(model, {
                    messages,
                    max_tokens: 2048,
                    ...(jsonMode ? { response_format: { type: "json_schema", json_schema: schema } } : {})
                });
                const result = readJson(answer?.response);
                if (result) return reply(200, { result, remaining: Math.max(0, limit - used) });
                lastError = "the answer wasn't JSON";
            } catch (error) {
                if (isAllowanceUsedUp(error)) {
                    await giveBack(env.AI_USAGE, user.id, day);
                    return reply(429, { error: "daily_allowance", detail: "The built-in AI has used up today's allowance." });
                }
                lastError = String(error?.message || error).slice(0, 200);
            }
        }
    }
    await giveBack(env.AI_USAGE, user.id, day);
    return reply(502, { error: `The model didn't answer: ${lastError}` });
}

const isAllowanceUsedUp = error => /4006|allocation|neurons|quota/i.test(String(error?.message || error));

export const USAGE_TABLE_SQL =
    "CREATE TABLE IF NOT EXISTS ai_usage (user_id TEXT NOT NULL, day TEXT NOT NULL, count INTEGER NOT NULL DEFAULT 0, " +
    "PRIMARY KEY (user_id, day))";

// Once per isolate per database: the function works right after the D1 binding is added, before any migration is run.
const readyTables = new WeakMap();
function ensureTable(db) {
    if (!readyTables.has(db)) readyTables.set(db, db.prepare(USAGE_TABLE_SQL).run().catch(error => { readyTables.delete(db); throw error; }));
    return readyTables.get(db);
}

/**
 * Counts one request for the user's day and answers the new count, or null if the limit was already reached.
 * The check and the increment are a single statement, so concurrent requests can't both take the last slot.
 */
export async function takeOne(db, userId, day, limit) {
    await ensureTable(db);
    const row = await db.prepare(
        "INSERT INTO ai_usage (user_id, day, count) VALUES (?1, ?2, 1) " +
        "ON CONFLICT (user_id, day) DO UPDATE SET count = count + 1 WHERE count < ?3 " +
        "RETURNING count"
    ).bind(userId, day, limit).first();
    if (!row) return null;
    // The user's first request of the day: drop their older days, only today's row is ever needed.
    if (row.count === 1) await db.prepare("DELETE FROM ai_usage WHERE user_id = ?1 AND day < ?2").bind(userId, day).run();
    return row.count;
}

/**
 * Gives back one counted request. Decrements in place, so it never overwrites other requests' counts.
 * Best effort: if D1 fails here the user only loses one request, and the error answer still goes out.
 */
export async function giveBack(db, userId, day) {
    try {
        await db.prepare("UPDATE ai_usage SET count = count - 1 WHERE user_id = ?1 AND day = ?2 AND count > 0").bind(userId, day).run();
    } catch { }
}

/** The model's answer as an object: already parsed (JSON mode), or the first {...} in its text. */
export function readJson(response) {
    if (response && typeof response === "object") return response;
    const found = String(response ?? "").match(/\{[\s\S]*\}/);
    if (!found) return null;
    try {
        const parsed = JSON.parse(found[0]);
        return parsed && typeof parsed === "object" ? parsed : null;
    } catch {
        return null;
    }
}

/** Asks Supabase who the token belongs to (it rejects expired or forged tokens). Supabase's public values come from the site's appsettings.json. */
async function signedInUser(token, request, env) {
    try {
        const settings = await (await env.ASSETS.fetch(new URL("/appsettings.json", request.url))).json();
        const { Url: url, PublishableKey: key } = settings.Supabase || {};
        if (!url || !key) return null;
        const response = await fetch(`${url.replace(/\/$/, "")}/auth/v1/user`, { headers: { apikey: key, Authorization: `Bearer ${token}` } });
        if (!response.ok) return null;
        const user = await response.json();
        return user?.id ? { id: user.id } : null;
    } catch {
        return null;
    }
}

/** Gemini's response_schema (type: "OBJECT", ...) to standard JSON Schema (type: "object", ...). */
export function toJsonSchema(schema) {
    if (!schema || typeof schema !== "object" || Array.isArray(schema)) return null;
    const out = {};
    for (const [name, value] of Object.entries(schema)) {
        if (name === "type" && typeof value === "string") out.type = value.toLowerCase();
        else if (name === "properties" && value && typeof value === "object")
            out.properties = Object.fromEntries(Object.entries(value).map(([key, child]) => [key, toJsonSchema(child)]));
        else if (name === "items") out.items = toJsonSchema(value);
        else if (["required", "enum", "description"].includes(name)) out[name] = value;
    }
    if (out.type === "object" && !out.required && out.properties) out.required = Object.keys(out.properties);
    return out;
}

function reply(status, body) {
    return new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json", "Cache-Control": "no-store" } });
}
