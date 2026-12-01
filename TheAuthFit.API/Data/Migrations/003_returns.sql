-- ============================================================
-- The Auth Fit (TFA) - migration 003
-- Customer-facing return/refund requests, tied to a specific order item so both the
-- shopper and admin can see exactly which product/size/color it refers to.
-- ============================================================

CREATE TABLE return_requests (
    id              UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    order_id        UUID NOT NULL REFERENCES orders(id),
    order_item_id   UUID NOT NULL REFERENCES order_items(id),
    user_id         UUID NOT NULL REFERENCES users(id),
    reason          VARCHAR(30) NOT NULL,   -- FAULTY, WRONG_ITEM, WRONG_SIZE, NOT_AS_DESCRIBED, CHANGED_MIND, OTHER
    description     TEXT,
    status          VARCHAR(20) NOT NULL DEFAULT 'PENDING', -- PENDING, APPROVED, REJECTED, COMPLETED
    admin_notes     TEXT,
    created_at      TIMESTAMPTZ DEFAULT now(),
    resolved_at     TIMESTAMPTZ
);

CREATE INDEX idx_return_requests_user ON return_requests(user_id);
CREATE INDEX idx_return_requests_order ON return_requests(order_id);
CREATE INDEX idx_return_requests_status ON return_requests(status);
