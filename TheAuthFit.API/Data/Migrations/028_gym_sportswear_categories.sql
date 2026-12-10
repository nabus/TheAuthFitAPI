-- Adds product-TYPE categories for the brand's gym wear / sportswear / yoga pivot. These are a
-- second, independent dimension from the existing demographic categories (Men, Women, Kids,
-- Unisex, Accessories - from 002_seed.sql), which stay as-is: a product is tagged with one of
-- each ("Men" + "Gym Wear", say) via the same many-to-many product_categories table - there is no
-- parent/child relationship between the two dimensions, and the frontend's Shop page filters on
-- them independently (see ProductsController.cs's `type` query param, separate from `category`).
INSERT INTO categories (name, slug) VALUES
 ('Gym Wear', 'gym-wear'),
 ('Sportswear', 'sportswear'),
 ('Yoga', 'yoga'),
 ('Gear & Accessories', 'gear-accessories')
ON CONFLICT DO NOTHING;
