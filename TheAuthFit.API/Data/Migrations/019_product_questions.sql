-- ============================================================
-- The Auth Fit (TFA) - product Q&A ("ask a question" on the product page)
-- Run AFTER 001-018.
-- Any logged-in shopper can ask (no purchase required, unlike product_reviews - Q&A exists
-- for people still deciding whether to buy). answer_text/answered_at/answered_by_user_id
-- stay NULL until an admin answers from the admin panel. is_visible lets a moderator hide a
-- spam/off-topic question without deleting it outright.
-- ============================================================
CREATE TABLE IF NOT EXISTS product_questions (
    id                   UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    product_id           UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    user_id              UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    question_text        VARCHAR(500) NOT NULL,
    answer_text          VARCHAR(2000),
    answered_by_user_id  UUID REFERENCES admin_users(id),
    answered_at          TIMESTAMPTZ,
    is_visible           BOOLEAN NOT NULL DEFAULT TRUE,
    created_at           TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_product_questions_product ON product_questions(product_id, created_at DESC);
