-- ============================================================
-- The Auth Fit (TFA) - order tracking
-- Run AFTER 001/002/003. Safe to run once; uses IF NOT EXISTS where possible.
-- ============================================================
ALTER TABLE orders ADD COLUMN IF NOT EXISTS courier_name    VARCHAR(100);
ALTER TABLE orders ADD COLUMN IF NOT EXISTS tracking_number VARCHAR(100);
ALTER TABLE orders ADD COLUMN IF NOT EXISTS tracking_url    VARCHAR(500);
ALTER TABLE orders ADD COLUMN IF NOT EXISTS shipped_at      TIMESTAMPTZ;
ALTER TABLE orders ADD COLUMN IF NOT EXISTS delivered_at    TIMESTAMPTZ;

-- One row per status change - powers the tracking timeline shown to the customer.
CREATE TABLE IF NOT EXISTS order_status_history (
    id          UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    order_id    UUID NOT NULL REFERENCES orders(id) ON DELETE CASCADE,
    status      VARCHAR(30) NOT NULL,
    note        VARCHAR(300),
    created_at  TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_order_status_history_order ON order_status_history(order_id, created_at);

-- Backfill: give every existing order a first history row with its current status.
INSERT INTO order_status_history (order_id, status, note, created_at)
SELECT o.id, o.status, 'Order placed', o.placed_at
FROM orders o
WHERE NOT EXISTS (SELECT 1 FROM order_status_history h WHERE h.order_id = o.id);
