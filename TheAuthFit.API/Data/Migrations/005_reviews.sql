-- ============================================================
-- The Auth Fit (TFA) - product reviews (star rating + comment + photos)
-- Run AFTER 001-004.
-- One review per customer per product (a customer edits theirs rather than posting more).
-- Only verified buyers can create one - enforced by the API, not the database.
-- ============================================================
CREATE TABLE IF NOT EXISTS product_reviews (
    id          UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    product_id  UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    user_id     UUID NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    rating      INT  NOT NULL CHECK (rating BETWEEN 1 AND 5),
    comment     VARCHAR(2000),
    is_visible  BOOLEAN NOT NULL DEFAULT TRUE,     -- admin can hide a review without deleting it
    created_at  TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at  TIMESTAMPTZ,
    CONSTRAINT uq_review_per_user_product UNIQUE (product_id, user_id)
);
CREATE INDEX IF NOT EXISTS ix_product_reviews_product ON product_reviews(product_id, created_at DESC);

CREATE TABLE IF NOT EXISTS review_images (
    id          UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    review_id   UUID NOT NULL REFERENCES product_reviews(id) ON DELETE CASCADE,
    image_url   VARCHAR(500) NOT NULL,
    thumb_url   VARCHAR(500) NOT NULL,
    sort_order  INT NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_review_images_review ON review_images(review_id);
