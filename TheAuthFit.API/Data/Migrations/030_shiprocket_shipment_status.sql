-- Persists Shiprocket's own raw shipment-status string on the order itself, instead of letting
-- it be collapsed into our coarse order pipeline (PACKED/SHIPPED/DELIVERED/...) or discarded.
-- Lets the new admin Shipments page show Shiprocket's own wording (e.g. "OUT FOR DELIVERY",
-- "RTO INITIATED") even for events that don't move our coarse status forward.
ALTER TABLE orders ADD COLUMN IF NOT EXISTS shiprocket_status VARCHAR(100);
ALTER TABLE orders ADD COLUMN IF NOT EXISTS shiprocket_status_updated_at TIMESTAMPTZ;
