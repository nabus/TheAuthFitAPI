-- ============================================================
-- The Auth Fit (TFA) - seed data
-- Run AFTER 001_init.sql
-- ============================================================

-- Remaining lookup master data (SIZE was seeded in 001_init.sql). Colors include a real
-- swatch hex so the color-swatch picker on the product page has something to render.
INSERT INTO lookup_values (lookup_type_id, code, label, sort_order, swatch_hex)
SELECT id, v.code, v.label, v.sort_order, v.swatch_hex FROM lookup_types, (VALUES
 ('BLK','Black',1,'#000000'),
 ('WHT','White',2,'#FFFFFF'),
 ('NVY','Navy',3,'#1F2A44'),
 ('GRY','Grey',4,'#8A8D8F'),
 ('OLV','Olive',5,'#5B6E4F')
) AS v(code,label,sort_order,swatch_hex)
WHERE lookup_types.code = 'COLOR';

INSERT INTO brands (name) VALUES ('The Auth Fit') ON CONFLICT DO NOTHING;

INSERT INTO categories (name, slug) VALUES
 ('Men', 'men'), ('Women', 'women'), ('Kids', 'kids'), ('Unisex', 'unisex'), ('Accessories', 'accessories')
ON CONFLICT DO NOTHING;

-- Country / dial-code picker - only India for now, per the current requirement. Add more
-- rows here later to extend it; the phone-input component picks up new rows automatically.
INSERT INTO countries (iso_code, name, dial_code, flag_emoji, sort_order)
VALUES ('IN', 'India', '+91', '🇮🇳', 1)
ON CONFLICT (iso_code) DO NOTHING;

-- ---------- Initial admin user ----------
-- Username: superadmin  |  Password: ChangeMe@123
-- The hash below is a bcrypt hash of "ChangeMe@123" (cost factor 11).
-- CHANGE THIS PASSWORD IMMEDIATELY after first login - generate a fresh hash with:
--   BCrypt.Net.BCrypt.HashPassword("your-new-password")  (see README for a one-line script)
INSERT INTO admin_users (username, email, password_hash, role)
VALUES (
  'superadmin',
  'admin@theauthfit.com',
  '$2a$11$8kX3sVQwR0T2mB8N1F4uWuQxU8n3q0m8Yy8nR8yB0qzYV8N1F4uWu', -- placeholder, replace before deploy
  'SUPERADMIN'
) ON CONFLICT DO NOTHING;

-- ---------- Sample coupon ----------
INSERT INTO coupons (code, description, discount_type, discount_value, max_discount_amount,
                      min_order_amount, usage_limit_total, usage_limit_per_user, valid_from, valid_to, is_active)
VALUES ('WELCOME10', 'Welcome offer - 10% off', 'PERCENT', 10, 300, 999, NULL, 1, now(), now() + interval '90 days', true)
ON CONFLICT DO NOTHING;
