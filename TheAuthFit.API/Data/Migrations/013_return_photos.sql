-- Lets a shopper attach photos to a return request (e.g. proof a size/color is wrong, or that
-- an item arrived faulty/damaged), and lets admin view them when deciding the request. One row
-- per photo, same child-table pattern as product_images, rather than a comma-separated column.
CREATE TABLE IF NOT EXISTS return_request_photos (
    id                  UUID PRIMARY KEY DEFAULT uuid_generate_v4(),
    return_request_id   UUID NOT NULL REFERENCES return_requests(id) ON DELETE CASCADE,
    url                 VARCHAR(500) NOT NULL,
    sort_order          INT NOT NULL DEFAULT 0,
    created_at          TIMESTAMPTZ DEFAULT now()
);

CREATE INDEX IF NOT EXISTS idx_return_request_photos_request ON return_request_photos(return_request_id);
