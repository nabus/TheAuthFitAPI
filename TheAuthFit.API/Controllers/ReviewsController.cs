using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Product reviews: a 1-5 star rating, optional comment and up to 4 photos.
/// Reading is public. Writing is restricted to VERIFIED BUYERS - customers with a paid
/// order that contains the product (cancelled / returned / unpaid orders don't count).
/// Each customer has at most one review per product and can edit or delete it.
/// Defaults to requiring a DELIVERED order; set Reviews:RequireDelivered=false to allow any paid order.
/// </summary>
[ApiController]
public class ReviewsController : ControllerBase
{
    private const int MaxImages = 4;
    private const int MaxCommentLength = 2000;
    private const long MaxUploadSizeBytes = 8 * 1024 * 1024;
    private static readonly string[] PurchasedStatuses = { "PAID", "PACKED", "SHIPPED", "DELIVERED" };
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".webp" };

    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly IMemoryCache _cache;

    public ReviewsController(ApplicationDbContext db, IConfiguration config, IWebHostEnvironment env, IMemoryCache cache)
    {
        _db = db; _config = config; _env = env; _cache = cache;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private string BaseUrl()
    {
        var publicBase = _config["PublicBaseUrl"];
        return string.IsNullOrWhiteSpace(publicBase) ? $"{Request.Scheme}://{Request.Host}" : publicBase.TrimEnd('/');
    }

    private string[] EligibleStatuses() =>
        _config.GetValue<bool>("Reviews:RequireDelivered", true) ? new[] { "DELIVERED" } : PurchasedStatuses;

    /// <summary>"Naveen Bangwal" -> "Naveen B." so full names aren't shown publicly.</summary>
    public static string DisplayName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return "Customer";
        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 1 ? parts[0] : $"{parts[0]} {char.ToUpperInvariant(parts[^1][0])}.";
    }

    private async Task<bool> HasPurchased(Guid userId, Guid productId)
    {
        var statuses = EligibleStatuses();
        return await _db.OrderItems.AnyAsync(oi =>
            oi.Order!.UserId == userId && statuses.Contains(oi.Order.Status) &&
            _db.ProductVariants.Any(v => v.Id == oi.VariantId && v.ProductId == productId));
    }

    // ---------------------------------------------------------------- public: read

    [HttpGet("api/products/{slug}/reviews")]
    public async Task<IActionResult> List(string slug, [FromQuery] int page = 1, [FromQuery] int pageSize = 10)
    {
        var productId = await _db.Products.Where(p => p.Slug == slug).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        if (productId is null) return NotFound();

        pageSize = Math.Clamp(pageSize, 1, 50);
        page = Math.Max(page, 1);

        var visible = _db.ProductReviews.Where(r => r.ProductId == productId && r.IsVisible);

        var count = await visible.CountAsync();
        var average = count == 0 ? 0 : await visible.AverageAsync(r => (double)r.Rating);
        var grouped = await visible.GroupBy(r => r.Rating).Select(g => new { Rating = g.Key, Count = g.Count() }).ToListAsync();
        var distribution = new int[5];
        foreach (var g in grouped) if (g.Rating is >= 1 and <= 5) distribution[g.Rating - 1] = g.Count;

        var rows = await (from r in visible
                          join u in _db.Users on r.UserId equals u.Id
                          orderby r.CreatedAt descending
                          select new
                          {
                              r.Id,
                              r.Rating,
                              r.Comment,
                              r.CreatedAt,
                              u.FullName,
                              Images = r.Images.OrderBy(i => i.SortOrder).Select(i => new ReviewImageDto(i.ImageUrl, i.ThumbUrl)).ToList()
                          })
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        var items = rows.Select(r => new ReviewDto(r.Id, r.Rating, r.Comment, r.CreatedAt, DisplayName(r.FullName), r.Images)).ToList();
        return Ok(new ReviewListDto(new ReviewSummaryDto(Math.Round(average, 1), count, distribution), items));
    }

    // ---------------------------------------------------------- customer: own review

    /// <summary>Can this shopper review the product, and what have they already written?</summary>
    [HttpGet("api/products/{slug}/reviews/mine")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> Mine(string slug)
    {
        var productId = await _db.Products.Where(p => p.Slug == slug).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        if (productId is null) return NotFound();

        var userId = CurrentUserId;
        var canReview = await HasPurchased(userId, productId.Value);

        var review = await _db.ProductReviews.Include(r => r.Images)
            .FirstOrDefaultAsync(r => r.ProductId == productId && r.UserId == userId);
        var user = await _db.Users.FindAsync(userId);

        return Ok(new MyReviewStateDto(canReview, review is null ? null : ToDto(review, DisplayName(user?.FullName))));
    }

    /// <summary>Create or update the shopper's review (verified buyers only).</summary>
    [HttpPut("api/products/{slug}/reviews/mine")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> Upsert(string slug, UpsertReviewRequest req)
    {
        if (req.Rating < 1 || req.Rating > 5) return BadRequest(new { message = "Please choose a rating from 1 to 5 stars." });

        var comment = string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim();
        if (comment is { Length: > MaxCommentLength })
            return BadRequest(new { message = $"Comments can be at most {MaxCommentLength} characters." });

        var images = req.Images ?? new List<ReviewImageDto>();
        if (images.Count > MaxImages) return BadRequest(new { message = $"You can attach up to {MaxImages} photos." });

        // Photos must be ones we stored ourselves via /api/reviews/upload - never arbitrary URLs.
        var allowedPrefix = $"{BaseUrl()}/uploads/reviews/";
        if (images.Any(i => !i.Url.StartsWith(allowedPrefix, StringComparison.Ordinal) ||
                            !i.ThumbUrl.StartsWith(allowedPrefix, StringComparison.Ordinal)))
            return BadRequest(new { message = "Invalid photo. Please upload the photos again." });

        var productId = await _db.Products.Where(p => p.Slug == slug).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        if (productId is null) return NotFound();

        var userId = CurrentUserId;
        if (!await HasPurchased(userId, productId.Value))
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only customers who have purchased this product can review it." });

        var review = await _db.ProductReviews.Include(r => r.Images)
            .FirstOrDefaultAsync(r => r.ProductId == productId && r.UserId == userId);

        if (review is null)
        {
            review = new ProductReview { ProductId = productId.Value, UserId = userId };
            _db.ProductReviews.Add(review);
        }
        else
        {
            review.UpdatedAt = DateTime.UtcNow;
            // Drop the old photo rows; the new set is inserted below.
            _db.ReviewImages.RemoveRange(review.Images);
        }

        review.Rating = req.Rating;
        review.Comment = comment;

        // Inserted explicitly (not via review.Images.Add): rows that already carry a client-side
        // Guid key would otherwise be treated by EF as existing and sent as UPDATEs, which
        // fails with "expected to affect 1 row(s)".
        var newImages = images.Select((img, i) => new ReviewImage
        {
            ReviewId = review.Id,
            ImageUrl = img.Url,
            ThumbUrl = img.ThumbUrl,
            SortOrder = i
        }).ToList();
        _db.ReviewImages.AddRange(newImages);

        await _db.SaveChangesAsync();

        // A new/changed star rating moves the product's catalogue-wide average, which
        // ProductsController caches for the shop-page rating pill - evict it now so the next
        // product-list request recomputes rather than serving the pre-review average for up
        // to the cache's TTL.
        _cache.Remove(ProductAggregateCacheKeys.RatingStats);

        var user = await _db.Users.FindAsync(userId);
        return Ok(new ReviewDto(review.Id, review.Rating, review.Comment, review.CreatedAt, DisplayName(user?.FullName),
            newImages.Select(i => new ReviewImageDto(i.ImageUrl, i.ThumbUrl)).ToList()));
    }

    [HttpDelete("api/products/{slug}/reviews/mine")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> DeleteMine(string slug)
    {
        var userId = CurrentUserId;
        var review = await _db.ProductReviews
            .FirstOrDefaultAsync(r => r.UserId == userId && _db.Products.Any(p => p.Id == r.ProductId && p.Slug == slug));
        if (review is null) return NotFound();
        _db.ProductReviews.Remove(review);
        await _db.SaveChangesAsync();
        _cache.Remove(ProductAggregateCacheKeys.RatingStats);
        return NoContent();
    }

    private static ReviewDto ToDto(ProductReview r, string name) =>
        new(r.Id, r.Rating, r.Comment, r.CreatedAt, name,
            r.Images.OrderBy(i => i.SortOrder).Select(i => new ReviewImageDto(i.ImageUrl, i.ThumbUrl)).ToList());

    // ------------------------------------------------------------- customer: photos

    /// <summary>
    /// Stores one review photo: re-encoded as JPEG (long side max 1400px) plus a 300px square
    /// thumbnail. Re-encoding drops EXIF metadata, so a customer's GPS location in a phone
    /// photo is never published. Only customers who have bought something can upload.
    /// </summary>
    [HttpPost("api/reviews/upload")]
    [Authorize(Policy = "CustomerOnly")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> UploadPhoto(IFormFile file)
    {
        if (file is null || file.Length == 0) return BadRequest(new { message = "No file was uploaded." });
        if (file.Length > MaxUploadSizeBytes) return BadRequest(new { message = "Each photo must be 8 MB or smaller." });
        if (!AllowedExtensions.Contains(Path.GetExtension(file.FileName)))
            return BadRequest(new { message = "Only JPG, PNG or WEBP photos are allowed." });

        var userId = CurrentUserId;
        var statuses = EligibleStatuses();
        var hasAnyPurchase = await _db.Orders.AnyAsync(o => o.UserId == userId && statuses.Contains(o.Status));
        if (!hasAnyPurchase)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only customers who have made a purchase can upload review photos." });

        Image original;
        try
        {
            using var input = file.OpenReadStream();
            original = await Image.LoadAsync(input);
        }
        catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException)
        {
            return BadRequest(new { message = "That file isn't a readable photo." });
        }

        using (original)
        {
            // Apply the camera's rotation first (it lives in EXIF), THEN strip the metadata
            // (incl. GPS) - the other way round, phone photos would end up sideways.
            original.Mutate(ctx => ctx.AutoOrient());
            original.Metadata.ExifProfile = null;
            original.Metadata.IptcProfile = null;
            original.Metadata.XmpProfile = null;

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var id = Guid.NewGuid();
            var dir = Path.Combine(webRoot, "uploads", "reviews", id.ToString());
            Directory.CreateDirectory(dir);

            // Shrink only when larger than 1400px on the long side; smaller photos are kept as-is
            // (never enlarged). Re-encoding as JPEG also normalises PNG/WEBP uploads.
            using (var full = original.Clone(ctx =>
            {
                if (original.Width > 1400 || original.Height > 1400)
                    ctx.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(1400, 1400) });
            }))
                await full.SaveAsJpegAsync(Path.Combine(dir, "full.jpg"), new JpegEncoder { Quality = 82 });

            using (var thumb = original.Clone(ctx => ctx.Resize(new ResizeOptions
            {
                Mode = ResizeMode.Crop,
                Size = new Size(300, 300),
                Position = AnchorPositionMode.Center
            })))
                await thumb.SaveAsJpegAsync(Path.Combine(dir, "thumb.jpg"), new JpegEncoder { Quality = 80 });

            var baseUrl = BaseUrl();
            return Ok(new ReviewImageDto($"{baseUrl}/uploads/reviews/{id}/full.jpg", $"{baseUrl}/uploads/reviews/{id}/thumb.jpg"));
        }
    }
}