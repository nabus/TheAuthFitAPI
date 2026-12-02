-- "Notify me" for a size/color combination that doesn't exist as a variant yet (as opposed to
-- stock_alerts, which only tracks restocks of a variant that already exists). Size is stored as
-- plain text (matching the label the product page already shows), not a lookup FK, so no join
-- is needed to show it back to the shopper or to match it against a newly-added variant's size.
CREATE TABLE IF NOT EXISTS variant_availability_alerts (
    id uuid PRIMARY KEY,
    user_id uuid NOT NULL REFERENCES users(id),
    product_id uuid NOT NULL REFERENCES products(id),
    size varchar(50) NOT NULL,
    color_lookup_id int REFERENCES lookup_values(id),
    created_at timestamptz NOT NULL DEFAULT now(),
    notified_at timestamptz
);

CREATE INDEX IF NOT EXISTS ix_variant_availability_alerts_lookup
    ON variant_availability_alerts (product_id, size, color_lookup_id) WHERE notified_at IS NULL;
