-- Reverse-pickup tracking for approved return requests. A return's pickup_status starts
-- NOT_SCHEDULED, moves to SCHEDULED the moment admin approves it and Shiprocket confirms a
-- reverse-pickup shipment, FAILED if that call errors (admin can retry), or PICKED_UP once
-- admin confirms the courier has collected the item.
ALTER TABLE return_requests
    ADD COLUMN IF NOT EXISTS pickup_status VARCHAR(20) NOT NULL DEFAULT 'NOT_SCHEDULED',
    ADD COLUMN IF NOT EXISTS pickup_shiprocket_order_id VARCHAR(100),
    ADD COLUMN IF NOT EXISTS pickup_awb_code VARCHAR(100),
    ADD COLUMN IF NOT EXISTS pickup_courier_name VARCHAR(100),
    ADD COLUMN IF NOT EXISTS pickup_scheduled_at TIMESTAMPTZ,
    ADD COLUMN IF NOT EXISTS pickup_error VARCHAR(500);
