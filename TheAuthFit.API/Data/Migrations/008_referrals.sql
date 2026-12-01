-- Refer & Earn: referral codes, bank details (encrypted at the app layer), and
-- per-order commission records.

ALTER TABLE users ADD COLUMN IF NOT EXISTS referral_code text;
CREATE UNIQUE INDEX IF NOT EXISTS ux_users_referral_code
    ON users (referral_code) WHERE referral_code IS NOT NULL;

ALTER TABLE orders ADD COLUMN IF NOT EXISTS referral_code text;

CREATE TABLE IF NOT EXISTS referral_bank_details (
    id                      uuid PRIMARY KEY,
    user_id                 uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    account_holder_name     text NOT NULL,
    account_number_encrypted text NOT NULL,
    account_number_last4   text NOT NULL,
    ifsc                    text NOT NULL,
    updated_at              timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_referral_bank_details_user_id
    ON referral_bank_details (user_id);

CREATE TABLE IF NOT EXISTS referral_orders (
    id                  uuid PRIMARY KEY,
    order_id            uuid NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    referrer_user_id    uuid NOT NULL REFERENCES users(id),
    buyer_user_id       uuid NOT NULL REFERENCES users(id),
    code                text NOT NULL,
    order_value         numeric(12,2) NOT NULL,
    commission_rate     numeric(5,2) NOT NULL,
    commission_amount   numeric(12,2) NOT NULL,
    status              text NOT NULL DEFAULT 'PENDING',
    paid_at             timestamptz,
    payout_reference    text,
    created_at          timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_referral_orders_order_id
    ON referral_orders (order_id);
CREATE INDEX IF NOT EXISTS ix_referral_orders_referrer_user_id
    ON referral_orders (referrer_user_id);
