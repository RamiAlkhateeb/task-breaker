-- Per-user daily count of built-in AI requests (functions/api/ai.js, D1 binding "AI_USAGE").
-- The function also runs this CREATE on first use, so applying it by hand is optional:
--   npx wrangler d1 execute <database-name> --remote --file=d1/migrations/0001_ai_usage.sql
CREATE TABLE IF NOT EXISTS ai_usage (
    user_id TEXT NOT NULL,
    day     TEXT NOT NULL,              -- UTC date, YYYY-MM-DD
    count   INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (user_id, day)
);
