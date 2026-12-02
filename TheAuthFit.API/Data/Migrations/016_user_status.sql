-- Admin ability to deactivate (reversible, soft block) or blacklist (hard block) a customer
-- account from the new admin Users page. Every existing row defaults to ACTIVE, so no existing
-- shopper is affected until an admin explicitly changes someone's status.
-- Enforced in AuthController.Login (blocks DEACTIVATED and BLACKLISTED) and
-- OrdersController.Checkout (blocks BLACKLISTED from placing new orders even with an
-- already-issued, still-valid login token).
ALTER TABLE users ADD COLUMN IF NOT EXISTS status varchar(20) NOT NULL DEFAULT 'ACTIVE';
ALTER TABLE users ADD COLUMN IF NOT EXISTS status_reason text;
ALTER TABLE users ADD COLUMN IF NOT EXISTS status_changed_at timestamptz;
ALTER TABLE users ADD COLUMN IF NOT EXISTS status_changed_by varchar(100);

CREATE INDEX IF NOT EXISTS ix_users_status ON users (status);
