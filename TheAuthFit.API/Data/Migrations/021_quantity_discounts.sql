-- ============================================================
-- The Auth Fit (TFA) - store-wide "buy more, save more" quantity discount tiers
-- Run AFTER 001-020.
-- Cart-wide (not per-product): OrdersController.ComputePricing sums every item's quantity in
-- the cart, picks the single highest-min_qty active tier the total qualifies for, and applies
-- discount_percent to the whole subtotal, stacking additively with any coupon/first-order
-- discount. Seeded empty - an admin adds tiers from the admin panel; with zero rows nothing
-- changes for anyone (ComputePricing just finds no qualifying tier).
-- ============================================================
CREATE TABLE IF NOT EXISTS quantity_discount_tiers (
    id               SERIAL PRIMARY KEY,
    min_qty          INT NOT NULL CHECK (min_qty >= 1),
    discount_percent NUMERIC(5,2) NOT NULL CHECK (discount_percent > 0 AND discount_percent <= 100),
    is_active        BOOLEAN NOT NULL DEFAULT TRUE
);
CREATE INDEX IF NOT EXISTS ix_quantity_discount_tiers_active ON quantity_discount_tiers(min_qty) WHERE is_active;
