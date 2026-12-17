-- Admin-curated "Frequently bought together" pairings - see AdminProductPairingsController
-- (manage) and ProductsController.FrequentlyBoughtTogether (public display). Deliberately NOT
-- automatic/order-data-driven: an admin picks 1-3 paired products per product by hand.
CREATE TABLE IF NOT EXISTS product_pairings (
    id                 UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    product_id         UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    paired_product_id  UUID NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    sort_order         INT NOT NULL DEFAULT 0,
    created_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (product_id, paired_product_id)
);
CREATE INDEX IF NOT EXISTS ix_product_pairings_product_id ON product_pairings(product_id);
