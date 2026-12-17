using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Data;

public class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options) { }

    public DbSet<LookupType> LookupTypes => Set<LookupType>();
    public DbSet<LookupValue> LookupValues => Set<LookupValue>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<ProductPairing> ProductPairings => Set<ProductPairing>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<InventoryTransaction> InventoryTransactions => Set<InventoryTransaction>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<UserAddress> UserAddresses => Set<UserAddress>();
    public DbSet<OtpRequest> OtpRequests => Set<OtpRequest>();
    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<CouponRedemption> CouponRedemptions => Set<CouponRedemption>();
    public DbSet<Cart> Carts => Set<Cart>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<OrderStatusHistory> OrderStatusHistories => Set<OrderStatusHistory>();
    public DbSet<NotificationLog> NotificationLogs => Set<NotificationLog>();
    public DbSet<ReturnRequest> ReturnRequests => Set<ReturnRequest>();
    public DbSet<Country> Countries => Set<Country>();
    public DbSet<ProductReview> ProductReviews => Set<ProductReview>();
    public DbSet<ReviewImage> ReviewImages => Set<ReviewImage>();
    public DbSet<ReferralBankDetail> ReferralBankDetails => Set<ReferralBankDetail>();
    public DbSet<ReferralOrder> ReferralOrders => Set<ReferralOrder>();
    public DbSet<WishlistItem> WishlistItems => Set<WishlistItem>();
    public DbSet<StockAlert> StockAlerts => Set<StockAlert>();
    public DbSet<VariantAvailabilityAlert> VariantAvailabilityAlerts => Set<VariantAvailabilityAlert>();
    public DbSet<ReturnRequestPhoto> ReturnRequestPhotos => Set<ReturnRequestPhoto>();
    public DbSet<AppErrorLog> AppErrorLogs => Set<AppErrorLog>();
    public DbSet<ProductQuestion> ProductQuestions => Set<ProductQuestion>();
    public DbSet<QuantityDiscountTier> QuantityDiscountTiers => Set<QuantityDiscountTier>();
    public DbSet<LoyaltyTransaction> LoyaltyTransactions => Set<LoyaltyTransaction>();
    public DbSet<GiftCard> GiftCards => Set<GiftCard>();
    public DbSet<GiftCardTransaction> GiftCardTransactions => Set<GiftCardTransaction>();
    public DbSet<NewsletterSubscriber> NewsletterSubscribers => Set<NewsletterSubscriber>();
    public DbSet<MarketingCampaign> MarketingCampaigns => Set<MarketingCampaign>();
    public DbSet<BlogPost> BlogPosts => Set<BlogPost>();
    public DbSet<FeatureFlag> FeatureFlags => Set<FeatureFlag>();
    public DbSet<FeatureFlagAssignment> FeatureFlagAssignments => Set<FeatureFlagAssignment>();
    public DbSet<FeatureFlagEvent> FeatureFlagEvents => Set<FeatureFlagEvent>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Table names mapped to the snake_case Postgres schema in Data/Migrations/001_init.sql
        b.Entity<LookupType>().ToTable("lookup_types");
        b.Entity<LookupValue>().ToTable("lookup_values");
        b.Entity<Brand>().ToTable("brands");
        b.Entity<Category>().ToTable("categories");
        b.Entity<Product>().ToTable("products");
        b.Entity<ProductImage>().ToTable("product_images");
        b.Entity<ProductVariant>().ToTable("product_variants")
            .HasIndex(v => v.VariantSku).IsUnique();
        b.Entity<InventoryTransaction>().ToTable("inventory_transactions");
        b.Entity<AppUser>().ToTable("users")
            .HasIndex(u => u.Email).IsUnique();
        b.Entity<AppUser>().HasIndex(u => u.Phone).IsUnique();
        b.Entity<UserAddress>().ToTable("user_addresses");
        b.Entity<OtpRequest>().ToTable("otp_requests");
        b.Entity<AdminUser>().ToTable("admin_users")
            .HasIndex(a => a.Username).IsUnique();
        b.Entity<Coupon>().ToTable("coupons")
            .HasIndex(c => c.Code).IsUnique();
        b.Entity<CouponRedemption>().ToTable("coupon_redemptions");
        b.Entity<Cart>().ToTable("carts");
        b.Entity<CartItem>().ToTable("cart_items");
        b.Entity<Order>().ToTable("orders")
            .HasIndex(o => o.OrderNumber).IsUnique();
        b.Entity<OrderItem>().ToTable("order_items");
        b.Entity<OrderStatusHistory>().ToTable("order_status_history");
        b.Entity<NotificationLog>().ToTable("notification_log");
        b.Entity<ReturnRequest>().ToTable("return_requests");
        b.Entity<ReturnRequest>().HasOne(r => r.Order).WithMany().HasForeignKey(r => r.OrderId);
        b.Entity<ReturnRequest>().HasOne(r => r.OrderItem).WithMany().HasForeignKey(r => r.OrderItemId);
        b.Entity<ReturnRequestPhoto>().ToTable("return_request_photos");
        b.Entity<ReturnRequest>().HasMany(r => r.Photos).WithOne(p => p.ReturnRequest).HasForeignKey(p => p.ReturnRequestId);
        b.Entity<Country>().ToTable("countries").HasIndex(c => c.IsoCode).IsUnique();

        b.Entity<Product>().HasMany(p => p.Images).WithOne().HasForeignKey(i => i.ProductId);
        b.Entity<Product>().HasMany(p => p.Variants).WithOne(v => v.Product).HasForeignKey(v => v.ProductId);
        // Two FKs to the same Products table (ProductId/PairedProductId) - both configured
        // explicitly so EF never guesses which column backs which navigation.
        b.Entity<ProductPairing>().ToTable("product_pairings");
        b.Entity<ProductPairing>().HasOne(pp => pp.Product).WithMany().HasForeignKey(pp => pp.ProductId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ProductPairing>().HasOne(pp => pp.PairedProduct).WithMany().HasForeignKey(pp => pp.PairedProductId).OnDelete(DeleteBehavior.Cascade);
        // Explicit join-table configuration: the implicit convention EF Core would use
        // by default doesn't reliably match the exact "product_id"/"category_id" column
        // names already defined in 001_init.sql, so both FK columns are named explicitly
        // here to guarantee they line up with the real schema.
        b.Entity<Product>().HasMany(p => p.Categories).WithMany(c => c.Products)
            .UsingEntity<Dictionary<string, object>>(
                "product_categories",
                j => j.HasOne<Category>().WithMany().HasForeignKey("category_id"),
                j => j.HasOne<Product>().WithMany().HasForeignKey("product_id"),
                j =>
                {
                    j.HasKey("product_id", "category_id");
                    j.ToTable("product_categories");
                });
        // Explicit FK: UserAddress.UserId -> users.id. Without this EF's convention expects
        // "AppUserId" (entity is AppUser) and generates a non-existent app_user_id column.
        b.Entity<AppUser>().HasMany(u => u.Addresses).WithOne().HasForeignKey(a => a.UserId);
        b.Entity<ProductReview>().ToTable("product_reviews");
        b.Entity<ProductReview>().HasIndex(r => new { r.ProductId, r.UserId }).IsUnique();
        b.Entity<ReviewImage>().ToTable("review_images");
        b.Entity<ProductReview>().HasMany(r => r.Images).WithOne().HasForeignKey(i => i.ReviewId);
        b.Entity<ProductQuestion>().ToTable("product_questions");
        b.Entity<QuantityDiscountTier>().ToTable("quantity_discount_tiers");
        b.Entity<LoyaltyTransaction>().ToTable("loyalty_transactions");
        b.Entity<GiftCard>().ToTable("gift_cards")
            .HasIndex(g => g.Code).IsUnique();
        b.Entity<GiftCardTransaction>().ToTable("gift_card_transactions");
        b.Entity<NewsletterSubscriber>().ToTable("newsletter_subscribers")
            .HasIndex(s => s.Email).IsUnique();
        b.Entity<NewsletterSubscriber>().HasIndex(s => s.UnsubscribeToken).IsUnique();
        b.Entity<MarketingCampaign>().ToTable("marketing_campaigns");
        b.Entity<BlogPost>().ToTable("blog_posts")
            .HasIndex(p => p.Slug).IsUnique();
        b.Entity<Cart>().HasMany(c => c.Items).WithOne().HasForeignKey(i => i.CartId);
        b.Entity<Order>().HasMany(o => o.Items).WithOne(i => i.Order).HasForeignKey(i => i.OrderId);
        b.Entity<Order>().HasMany(o => o.History).WithOne().HasForeignKey(h => h.OrderId);

        // Refer & Earn: a user's code is unique but may be null until they first visit the
        // Refer & Earn page, so this is a partial unique index (see 008_referrals.sql) rather
        // than a plain IsUnique(), which would reject every second NULL under some providers.
        b.Entity<ReferralBankDetail>().ToTable("referral_bank_details").HasIndex(r => r.UserId).IsUnique();
        b.Entity<ReferralOrder>().ToTable("referral_orders")
            .HasIndex(r => r.OrderId).IsUnique();
        b.Entity<ReferralOrder>().HasOne(r => r.Order).WithMany().HasForeignKey(r => r.OrderId);

        b.Entity<WishlistItem>().ToTable("wishlist_items")
            .HasIndex(w => new { w.UserId, w.ProductId }).IsUnique();
        b.Entity<StockAlert>().ToTable("stock_alerts")
            .HasIndex(s => new { s.UserId, s.VariantId }).IsUnique();
        b.Entity<VariantAvailabilityAlert>().ToTable("variant_availability_alerts");

        b.Entity<AppErrorLog>().ToTable("app_error_logs")
            .HasIndex(l => l.OccurredAt).IsDescending();

        b.Entity<FeatureFlag>().ToTable("feature_flags")
            .HasIndex(f => f.Key).IsUnique();
        b.Entity<FeatureFlagAssignment>().ToTable("feature_flag_assignments")
            .HasIndex(a => new { a.FlagId, a.SubjectKey }).IsUnique();
        b.Entity<FeatureFlagEvent>().ToTable("feature_flag_events");
    }
}