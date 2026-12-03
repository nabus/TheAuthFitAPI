-- Adds a free-text landmark to a saved address (a nearby reference point for the delivery
-- rider, e.g. "Near City Mall") alongside the existing Line1/Line2. Nullable, so every existing
-- address keeps working with no landmark set until the shopper edits it.
ALTER TABLE user_addresses ADD COLUMN IF NOT EXISTS landmark text;
