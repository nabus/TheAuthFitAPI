-- Loyalty points program: an append-only ledger (balance = SUM(points) per user), plus how many
-- points an order redeemed (already folded into its discount_amount - kept separately so the
-- matching ledger row can be written once payment is confirmed, same timing as coupon redemption).
CREATE TABLE IF NOT EXISTS loyalty_transactions (
    id BIGSERIAL PRIMARY KEY,
    user_id UUID NOT NULL REFERENCES users(id),
    order_id UUID NULL REFERENCES orders(id),
    type VARCHAR(20) NOT NULL,
    points INT NOT NULL,
    description VARCHAR(255),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_loyalty_transactions_user_id ON loyalty_transactions(user_id);

ALTER TABLE orders ADD COLUMN IF NOT EXISTS points_redeemed INT NOT NULL DEFAULT 0;
