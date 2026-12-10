-- Hides "Kids" from the storefront for now (gym/sportswear/fitness pivot) without destroying
-- data: is_active = false removes it from every active-category query (BotController's
-- crawler-rendered nav, SeoController's sitemap, LookupController's public category list) and
-- from new product tagging in the admin panel's category picker. It stays fully visible in
-- AdminLookupController's unfiltered category list, so an admin can still see it, re-activate it,
-- or manage any products already tagged "Kids" - nothing here touches product_categories rows.
-- To bring it back later: UPDATE categories SET is_active = true WHERE slug = 'kids';
UPDATE categories SET is_active = false WHERE slug = 'kids';
