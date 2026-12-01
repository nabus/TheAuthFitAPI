-- ============================================================
-- The Auth Fit (TFA) - optional gender on the customer profile
-- Run AFTER 001-005. Optional: stays NULL unless the shopper chooses to set it on My profile.
-- ============================================================
ALTER TABLE users ADD COLUMN IF NOT EXISTS gender VARCHAR(20);   -- MALE | FEMALE | OTHER | NULL (not shared)
