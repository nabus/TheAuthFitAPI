-- Free-text fabric/care details per product, shown in a dedicated "Fabric & Care" section on
-- the product page - see ProductsController.GetBySlug and AdminProductsController.
ALTER TABLE products ADD COLUMN IF NOT EXISTS fabric_details TEXT;
