-- Shiprocket integration: correlation ids returned when a shipment is created, so the
-- order can be looked up or acted on again via Shiprocket's API later (cancellation, etc).
-- CourierName / TrackingNumber / TrackingUrl / ShippedAt / DeliveredAt already exist on
-- orders from an earlier migration and are reused rather than duplicated.

ALTER TABLE orders ADD COLUMN IF NOT EXISTS shiprocket_order_id text;
ALTER TABLE orders ADD COLUMN IF NOT EXISTS shiprocket_shipment_id text;
