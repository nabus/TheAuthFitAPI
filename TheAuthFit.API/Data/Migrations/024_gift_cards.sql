-- Gift cards / store credit: an append-only ledger (balance = SUM(amount) per card), plus how
-- much gift card value an order redeemed (already folded into its discount_amount - kept
-- separately so the matching ledger row can be written once payment is confirmed, same timing
-- as coupon redemption / loyalty points).
CREATE TABLE IF NOT EXISTS gift_cards (
    id UUID PRIMARY KEY,
    code VARCHAR(32) NOT NULL UNIQUE,
    initial_value NUMERIC(10,2) NOT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'PENDING_PAYMENT',
    purchased_by_user_id UUID NULL REFERENCES users(id),
    recipient_email VARCHAR(255),
    recipient_name VARCHAR(255),
    sender_name VARCHAR(255),
    message VARCHAR(500),
    expires_at TIMESTAMPTZ NULL,
    payment_ref_id VARCHAR(100),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_gift_cards_code ON gift_cards(code);

CREATE TABLE IF NOT EXISTS gift_card_transactions (
    id BIGSERIAL PRIMARY KEY,
    gift_card_id UUID NOT NULL REFERENCES gift_cards(id),
    order_id UUID NULL REFERENCES orders(id),
    type VARCHAR(20) NOT NULL,
    amount NUMERIC(10,2) NOT NULL,
    description VARCHAR(255),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_gift_card_transactions_gift_card_id ON gift_card_transactions(gift_card_id);

ALTER TABLE orders ADD COLUMN IF NOT EXISTS gift_card_id UUID NULL REFERENCES gift_cards(id);
ALTER TABLE orders ADD COLUMN IF NOT EXISTS gift_card_amount_redeemed NUMERIC(10,2) NOT NULL DEFAULT 0;
