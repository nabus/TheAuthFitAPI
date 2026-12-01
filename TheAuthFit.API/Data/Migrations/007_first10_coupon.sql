-- FIRST10: 10% off for first-time buyers on orders above Rs 1000 (applied automatically at checkout).
INSERT INTO coupons (code, description, discount_type, discount_value, max_discount_amount,
                     min_order_amount, usage_limit_total, usage_limit_per_user, valid_from, valid_to, is_active)
VALUES ('FIRST10', 'First order - 10% off above Rs 1000', 'PERCENT', 10, NULL,
        1000.01, NULL, 1, now(), now() + interval '10 years', true)
ON CONFLICT (code) DO UPDATE SET
    discount_type = 'PERCENT', discount_value = 10, min_order_amount = 1000.01,
    usage_limit_per_user = 1, is_active = true;
