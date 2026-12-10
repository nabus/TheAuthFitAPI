-- Exchange flow (swap size/color) on top of the existing return_requests table: a return can
-- now be Type = 'EXCHANGE' instead of 'RETURN', with the target variant the shopper asked for.
ALTER TABLE return_requests ADD COLUMN IF NOT EXISTS type VARCHAR(20) NOT NULL DEFAULT 'RETURN';
ALTER TABLE return_requests ADD COLUMN IF NOT EXISTS exchange_to_variant_id UUID NULL REFERENCES product_variants(id);
ALTER TABLE return_requests ADD COLUMN IF NOT EXISTS exchange_to_size_snapshot VARCHAR(50);
ALTER TABLE return_requests ADD COLUMN IF NOT EXISTS exchange_to_color_snapshot VARCHAR(50);
