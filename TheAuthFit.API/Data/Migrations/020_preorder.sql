-- ============================================================
-- The Auth Fit (TFA) - pre-order for out-of-stock variants
-- Run AFTER 001-019.
-- allow_preorder/preorder_eta let an admin keep selling a variant through checkout even at
-- stock_qty <= 0 (CartController/OrdersController gate on this instead of stock_qty alone).
-- is_preorder on order_items is a snapshot of whether a line only went through because of
-- that flag, taken at order-placement time - it stays accurate even if the admin later turns
-- allow_preorder back off for the variant.
-- ============================================================
ALTER TABLE product_variants ADD COLUMN IF NOT EXISTS allow_preorder BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE product_variants ADD COLUMN IF NOT EXISTS preorder_eta VARCHAR(100);

ALTER TABLE order_items ADD COLUMN IF NOT EXISTS is_preorder BOOLEAN NOT NULL DEFAULT FALSE;
