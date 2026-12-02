-- Wishlist: one row per (user, product) the shopper has saved. Unique on the pair so
-- re-clicking the heart toggles rather than duplicating.
CREATE TABLE IF NOT EXISTS wishlist_items (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    product_id uuid NOT NULL REFERENCES products(id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (user_id, product_id)
);

-- Back-in-stock notifications: one row per (user, variant) subscription. notified_at is set
-- once the "stock replenished" email has actually gone out, so a variant that goes in/out of
-- stock repeatedly doesn't spam the same subscriber - AdminInventoryController.Adjust and
-- AdminProductsController.Update clear it back to null if the variant drops to zero again
-- after notifying, so a fresh restock notifies again.
CREATE TABLE IF NOT EXISTS stock_alerts (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    variant_id uuid NOT NULL REFERENCES product_variants(id) ON DELETE CASCADE,
    created_at timestamptz NOT NULL DEFAULT now(),
    notified_at timestamptz,
    UNIQUE (user_id, variant_id)
);

-- Abandoned-cart recovery: a cart is only useful to email/SMS once it's linked to a logged-in
-- shopper (anonymous session carts have no contact info) - see CartController.Link, called by
-- the frontend right after login. reminder_sent_at blocks sending more than one reminder for
-- the same cart contents.
ALTER TABLE carts ADD COLUMN IF NOT EXISTS reminder_sent_at timestamptz;

-- To create a view-only "support" admin (can see orders/returns/reviews/referrals/inventory,
-- but not touch products, coupons, referral payouts, or stock adjustments - see the
-- "AdminManage" policy in Program.cs), insert a row with role='SUPPORT'. Postgres's pgcrypto
-- extension can generate a bcrypt hash BCrypt.Net-Next (used by AdminAuthController) can
-- verify directly, since both produce standard $2a$/$2b$ bcrypt hashes:
--   CREATE EXTENSION IF NOT EXISTS pgcrypto;
--   INSERT INTO admin_users (id, username, email, password_hash, role, is_active)
--   VALUES (gen_random_uuid(), 'support1', 'support1@theauthfit.com',
--           crypt('ChosenPassword123', gen_salt('bf')), 'SUPPORT', true);
