// node --test tests/functions/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { DatabaseSync } from "node:sqlite";
import { onRequestPost, toJsonSchema, readJson, takeOne, giveBack } from "../../functions/api/ai.js";

const schema = { type: "OBJECT", properties: { tasks: { type: "ARRAY", items: { type: "STRING" } } } };

/**
 * A D1 database for tests: Cloudflare's D1 API (prepare/bind/first/run/all) over an in-memory SQLite, so the
 * real SQL runs. Every call yields to the event loop first, like a network round trip, so parallel requests
 * interleave the way they do in production.
 */
function fakeD1() {
    const sqlite = new DatabaseSync(":memory:");
    const tick = () => new Promise(resolve => setImmediate(resolve));
    const statement = (sql, params = []) => ({
        bind: (...values) => statement(sql, values),
        first: async () => { await tick(); return sqlite.prepare(sql).get(...params) ?? null; },
        all: async () => { await tick(); return { results: sqlite.prepare(sql).all(...params) }; },
        run: async () => { await tick(); sqlite.prepare(sql).run(...params); return { success: true }; }
    });
    return { prepare: sql => statement(sql), sqlite };
}

const countOf = (db, userId = "user-1") =>
    db.sqlite.prepare("SELECT COALESCE(SUM(count), 0) AS n FROM ai_usage WHERE user_id = ?").get(userId).n;

function setup(run, db = fakeD1()) {
    const env = {
        AI: { run },
        AI_USAGE: db,
        ASSETS: { fetch: async () => new Response(JSON.stringify({ Supabase: { Url: "https://x.supabase.co", PublishableKey: "pk" } })) }
    };
    globalThis.fetch = async (url, options) => options.headers.Authorization === "Bearer good"
        ? new Response(JSON.stringify({ id: "user-1" }))
        : new Response("{}", { status: 401 });
    const call = async (token = "good", body = { prompt: "Plan a party", schema }) => {
        const response = await onRequestPost({
            request: new Request("https://task-breaker.pages.dev/api/ai", { method: "POST", headers: token ? { Authorization: `Bearer ${token}` } : {}, body: JSON.stringify(body) }),
            env
        });
        return { status: response.status, body: await response.json() };
    };
    return { call, db, used: () => countOf(db) };
}

test("requests need a signed-in user", async () => {
    const { call } = setup(async () => ({ response: { tasks: ["a"] } }));
    assert.equal((await call(null)).status, 401);
    assert.equal((await call("forged")).status, 401);
});

test("answers with the model's JSON and counts the request", async () => {
    const { call, used } = setup(async () => ({ response: { tasks: ["Buy cake"] } }));
    const { status, body } = await call();
    assert.equal(status, 200);
    assert.deepEqual(body.result, { tasks: ["Buy cake"] });
    assert.equal(used(), 1);
});

test("stops at 20 requests a day", async () => {
    const { call } = setup(async () => ({ response: { tasks: ["a"] } }));
    for (let i = 0; i < 20; i++) assert.equal((await call()).status, 200);
    assert.equal((await call()).status, 429);
});

test("falls back to plain text and to the smaller model", async () => {
    const tried = [];
    const { call } = setup(async (model, input) => {
        tried.push(model);
        if (model.includes("70b")) throw new Error("overloaded");
        if (input.response_format) throw new Error("json mode not supported");
        return { response: 'Here you go: {"tasks":["x"]}' };
    });
    const { status, body } = await call();
    assert.equal(status, 200);
    assert.deepEqual(body.result, { tasks: ["x"] });
    assert.ok(tried.at(-1).includes("8b"));
});

test("a used-up account allowance is reported and not counted", async () => {
    const { call, used } = setup(async () => { throw new Error("4006: daily free allocation of neurons used up"); });
    const { status, body } = await call();
    assert.equal(status, 429);
    assert.equal(body.error, "daily_allowance");
    assert.equal(used(), 0);
});

test("Gemini schemas become JSON Schema", () => {
    assert.deepEqual(toJsonSchema({ type: "OBJECT", properties: { action: { type: "STRING", enum: ["add"] } } }),
        { type: "object", properties: { action: { type: "string", enum: ["add"] } }, required: ["action"] });
    assert.equal(readJson("no json"), null);
    assert.deepEqual(readJson('text {"a":1} text'), { a: 1 });
});

test("parallel requests can't slip past the daily limit", async () => {
    const { call, used } = setup(async () => ({ response: { tasks: ["a"] } }));
    const results = await Promise.all(Array.from({ length: 30 }, () => call()));
    assert.equal(results.filter(result => result.status === 200).length, 20);
    assert.equal(results.filter(result => result.status === 429).length, 10);
    assert.equal(used(), 20);
});

test("a failed request's refund doesn't overwrite a parallel request's count", async () => {
    // The first request fails on every model (refunded), the second succeeds; they run at the same time.
    const { call, used } = setup(async (model, input) => {
        if (input.messages.at(-1).content === "fail") throw new Error("overloaded");
        await new Promise(resolve => setTimeout(resolve, 5));
        return { response: { tasks: ["ok"] } };
    });
    const [failed, succeeded] = await Promise.all([
        call("good", { prompt: "fail", schema }),
        call("good", { prompt: "Plan a party", schema })
    ]);
    assert.equal(failed.status, 502);
    assert.equal(succeeded.status, 200);
    assert.equal(used(), 1);
});

test("remaining counts down from the limit", async () => {
    const { call } = setup(async () => ({ response: { tasks: ["a"] } }));
    assert.equal((await call()).body.remaining, 19);
    assert.equal((await call()).body.remaining, 18);
});

test("takeOne counts per user and day, keeps only today, and giveBack never goes below zero", async () => {
    const db = fakeD1();
    assert.equal(await takeOne(db, "a", "2026-11-25", 2), 1);
    assert.equal(await takeOne(db, "a", "2026-11-25", 2), 2);
    assert.equal(await takeOne(db, "a", "2026-11-25", 2), null);
    assert.equal(await takeOne(db, "b", "2026-11-25", 2), 1);
    // A new day starts from 1 and drops the user's older rows (not other users').
    assert.equal(await takeOne(db, "a", "2026-11-26", 2), 1);
    assert.deepEqual(db.sqlite.prepare("SELECT user_id, day, count FROM ai_usage ORDER BY user_id, day").all().map(row => ({ ...row })), [
        { user_id: "a", day: "2026-11-26", count: 1 },
        { user_id: "b", day: "2026-11-25", count: 1 }
    ]);
    await giveBack(db, "a", "2026-11-26");
    await giveBack(db, "a", "2026-11-26");
    assert.equal(countOf(db, "a"), 0);
});

test("a database error is answered 503", async () => {
    const broken = { prepare: () => ({ bind() { return this; }, first: async () => { throw new Error("D1 down"); }, run: async () => { throw new Error("D1 down"); } }) };
    const { call } = setup(async () => ({ response: { tasks: ["a"] } }), broken);
    assert.equal((await call()).status, 503);
});

test("without the D1 binding the function says it isn't set up", async () => {
    const { call } = setup(async () => ({ response: { tasks: ["a"] } }), null);
    assert.equal((await call()).status, 503);
});
