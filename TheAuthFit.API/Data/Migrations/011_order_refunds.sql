-- Real Razorpay refunds for cancelled orders (as opposed to the existing per-item return
-- refund in 010_refunds.sql, which only applies to the Returns & queries flow). Mirrors that
-- same shape so AdminOrdersController can issue one full-order refund once an order is
-- cancelled, and never twice.

ALTER TABLE orders ADD COLUMN IF NOT EXISTS refund_id text;
ALTER TABLE orders ADD COLUMN IF NOT EXISTS refunded_amount numeric(10,2);
ALTER TABLE orders ADD COLUMN IF NOT EXISTS refunded_at timestamptz;
