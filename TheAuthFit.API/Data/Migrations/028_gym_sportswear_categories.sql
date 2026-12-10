-- Adds product-type categories for the brand's gym wear / sportswear / fitness wear pivot.
-- The existing categories (Men, Women, Kids, Unisex, Accessories - from 002_seed.sql) are
-- demographic, not product-type, and stay as-is; these are additive, alongside them, so a
-- product can still be tagged "Men" + "Gym Wear" at once (product_categories is many-to-many).
INSERT INTO categories (name, slug) VALUES
 ('Gym Wear', 'gym-wear'),
 ('Sportswear', 'sportswear'),
 ('Fitness Wear', 'fitness-wear'),
 ('Gear & Accessories', 'gear-accessories')
ON CONFLICT DO NOTHING;
