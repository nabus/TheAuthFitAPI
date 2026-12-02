-- Real per-item Razorpay refunds for return requests: tracks the actual Razorpay refund id
-- and amount once AdminReturnsController successfully calls Razorpay's Refund API, so a
-- return can never be refunded twice and the confirmation SMS always reports the real
-- amount Razorpay refunded - not one admin typed by hand.

ALTER TABLE return_requests ADD COLUMN IF NOT EXISTS refund_id text;
ALTER TABLE return_requests ADD COLUMN IF NOT EXISTS refunded_amount numeric(10,2);
ALTER TABLE return_requests ADD COLUMN IF NOT EXISTS refunded_at timestamptz;
