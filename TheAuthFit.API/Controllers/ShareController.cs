using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Serves a server-rendered, crawler-only HTML page for a product: Open Graph/Twitter tags
/// (for link previews in WhatsApp/Telegram/Facebook/etc), Product/BreadcrumbList JSON-LD, and
/// real visible text content (name, price, description, availability, rating). This exists
/// because the storefront is a client-rendered Angular SPA with no server-side rendering, so a
/// crawler that doesn't execute JavaScript - a link-preview bot, Googlebot/Bingbot (which do
/// render JS but are faster and more reliably indexed when handed finished HTML directly), or
/// an AI crawler like GPTBot/ClaudeBot/PerplexityBot that never executes JavaScript at all -
/// would otherwise see only the empty SPA shell or the site-wide default tags baked into
/// index.html, regardless of which product was actually requested.
///
/// nginx is configured (see deployment-guide.md) to route ONLY requests from known bot/crawler
/// user-agents hitting /product/:slug to this endpoint - a real visitor's browser still gets the
/// normal Angular app untouched. This is "dynamic rendering" (serving an equivalent prerendered
/// page to crawlers of a JS-heavy site), which Google explicitly distinguishes from cloaking as
/// long as the content served to bots matches what a real visitor eventually sees - so whenever
/// the product page's own content changes, this should change to match.
/// </summary>
[ApiController]
[Route("api/share")]
public class ShareController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;
    public ShareController(ApplicationDbContext db, IConfiguration config) { _db = db; _config = config; }

    // Same PublicBaseUrl config key AdminUploadsController uses to build absolute image URLs -
    // reusing it here keeps "what domain is this site on" defined in exactly one place.
    private string SiteUrl => (_config["PublicBaseUrl"] ?? $"{Request.Scheme}://{Request.Host}").TrimEnd('/');

    private const string DefaultDescription = "Gym wear, sportswear and gear built for how you actually train. Fabrics that hold up through every rep, sizing that doesn't lie.";

    [HttpGet("product/{slug}")]
    public async Task<IActionResult> Product(string slug)
    {
        var p = await _db.Products
            .Include(x => x.Images)
            .Include(x => x.Brand)
            .Include(x => x.Variants)
            .Where(x => x.Slug == slug && x.IsActive)
            .Select(x => new
            {
                x.Id,
                x.Name,
                x.Sku,
                x.Description,
                BrandName = x.Brand != null ? x.Brand.Name : null,
                Price = x.DiscountPrice ?? x.BasePrice,
                InStock = x.Variants.Any(v => v.IsActive && (v.StockQty > 0 || v.AllowPreorder)),
                Sizes = x.Variants.Where(v => v.IsActive).Select(v => v.SizeLookup != null ? v.SizeLookup.Code : null)
                    .Where(s => s != null).Distinct().ToList(),
                ImageUrl = x.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                    ?? x.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
            })
            .FirstOrDefaultAsync();

        var pageUrl = $"{SiteUrl}/product/{slug}";
        var defaultImage = $"{SiteUrl}/assets/brand/logo-black.png";

        // A dead link (product deleted/deactivated since it was shared) still gets a usable
        // preview - the site-wide default - with a link into the live shop, rather than an
        // empty/broken-looking card or a 404 a crawler would drop from its index.
        if (p is null)
        {
            return Content(BuildHtml("The Auth Fit", DefaultDescription, defaultImage, $"{SiteUrl}/", BuildNotFoundBody()), "text/html");
        }

        // Kept as a plain list-then-average rather than one aggregate EF query, since a
        // GroupBy+Average projection down to a ValueTuple is the kind of shape EF Core's SQL
        // translator can refuse at runtime ("could not be translated") depending on provider
        // version - a review count per product is small enough that pulling the ratings into
        // memory first and averaging in .NET is simpler and just as fast.
        var ratings = await _db.ProductReviews.Where(r => r.IsVisible && r.ProductId == p.Id).Select(r => r.Rating).ToListAsync();
        var ratingCount = ratings.Count;
        var avgRating = ratingCount > 0 ? ratings.Average() : (double?)null;

        var title = $"{p.Name} | The Auth Fit";
        var description = !string.IsNullOrWhiteSpace(p.Description)
            ? (p.Description.Length > 200 ? p.Description[..200].TrimEnd() + "..." : p.Description)
            : $"{p.Name} - ₹{p.Price:0} at The Auth Fit.";
        // Product image URLs in the DB are stored relative (e.g. "/uploads/products/.../card.jpg"),
        // not absolute like AdminUploadsController's own output - OG crawlers (and the image
        // field of Product JSON-LD) require an absolute URL to actually resolve the image.
        var image = ToAbsolute(p.ImageUrl) ?? defaultImage;

        var jsonLd = BuildProductJsonLd(p.Name, p.Sku, description, image, pageUrl, p.Price, p.InStock,
            p.BrandName, ratingCount > 0 ? avgRating : null, ratingCount);
        var body = BuildProductBody(p.Name, p.BrandName, description, p.Price, p.InStock, p.Sizes!, pageUrl,
            ratingCount > 0 ? avgRating : null, ratingCount);

        return Content(BuildHtml(title, description, image, pageUrl, body, jsonLd), "text/html");
    }

    private string? ToAbsolute(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }
        return $"{SiteUrl}/{url.TrimStart('/')}";
    }

    private string BuildProductJsonLd(string name, string sku, string description, string image, string url,
        decimal price, bool inStock, string? brand, double? avgRating, int ratingCount)
    {
        var node = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Product",
            ["name"] = name,
            ["sku"] = sku,
            ["description"] = description,
            ["image"] = image,
            ["url"] = url,
            ["brand"] = new Dictionary<string, object?> { ["@type"] = "Brand", ["name"] = brand ?? "The Auth Fit" },
            ["offers"] = new Dictionary<string, object?>
            {
                ["@type"] = "Offer",
                ["url"] = url,
                ["priceCurrency"] = "INR",
                ["price"] = price,
                ["availability"] = inStock ? "https://schema.org/InStock" : "https://schema.org/OutOfStock",
                ["seller"] = new Dictionary<string, object?> { ["@type"] = "Organization", ["name"] = "The Auth Fit" }
            }
        };
        if (ratingCount > 0 && avgRating.HasValue)
        {
            node["aggregateRating"] = new Dictionary<string, object?>
            {
                ["@type"] = "AggregateRating",
                ["ratingValue"] = Math.Round(avgRating.Value, 1),
                ["reviewCount"] = ratingCount
            };
        }

        var breadcrumb = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "BreadcrumbList",
            ["itemListElement"] = new object[]
            {
                new Dictionary<string, object?> { ["@type"] = "ListItem", ["position"] = 1, ["name"] = "Home", ["item"] = $"{SiteUrl}/" },
                new Dictionary<string, object?> { ["@type"] = "ListItem", ["position"] = 2, ["name"] = "Shop", ["item"] = $"{SiteUrl}/shop" },
                new Dictionary<string, object?> { ["@type"] = "ListItem", ["position"] = 3, ["name"] = name, ["item"] = url }
            }
        };

        var opts = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        return $"<script type=\"application/ld+json\">{JsonSerializer.Serialize(node, opts)}</script>\n" +
               $"<script type=\"application/ld+json\">{JsonSerializer.Serialize(breadcrumb, opts)}</script>";
    }

    private string BuildProductBody(string name, string? brand, string description, decimal price, bool inStock,
        List<string> sizes, string url, double? avgRating, int ratingCount)
    {
        var sb = new StringBuilder();
        sb.Append("<nav><a href=\"/\">Home</a> &rsaquo; <a href=\"/shop\">Shop</a> &rsaquo; ").Append(WebUtility.HtmlEncode(name)).Append("</nav>\n");
        sb.Append("<h1>").Append(WebUtility.HtmlEncode(name)).Append("</h1>\n");
        if (!string.IsNullOrWhiteSpace(brand)) sb.Append("<p>Brand: ").Append(WebUtility.HtmlEncode(brand)).Append("</p>\n");
        sb.Append("<p><strong>₹").Append(price.ToString("0")).Append("</strong> - ")
          .Append(inStock ? "In stock" : "Out of stock").Append("</p>\n");
        if (ratingCount > 0 && avgRating.HasValue)
        {
            sb.Append("<p>Rated ").Append(Math.Round(avgRating.Value, 1)).Append(" out of 5 from ")
              .Append(ratingCount).Append(ratingCount == 1 ? " review</p>\n" : " reviews</p>\n");
        }
        if (sizes.Count > 0) sb.Append("<p>Available sizes: ").Append(WebUtility.HtmlEncode(string.Join(", ", sizes))).Append("</p>\n");
        sb.Append("<p>").Append(WebUtility.HtmlEncode(description)).Append("</p>\n");
        sb.Append("<p><a href=\"").Append(WebUtility.HtmlEncode(url)).Append("\">View full product page and photos &rarr;</a></p>\n");
        return sb.ToString();
    }

    private static string BuildNotFoundBody() =>
        "<h1>The Auth Fit</h1><p>" + WebUtility.HtmlEncode(DefaultDescription) + "</p><p><a href=\"/shop\">Browse the shop &rarr;</a></p>";

    private static string BuildHtml(string title, string description, string imageUrl, string pageUrl, string bodyHtml, string? jsonLd = null)
    {
        var t = WebUtility.HtmlEncode(title);
        var d = WebUtility.HtmlEncode(description);
        var i = WebUtility.HtmlEncode(imageUrl);
        var u = WebUtility.HtmlEncode(pageUrl);
        return $@"<!doctype html>
<html lang=""en"">
<head>
<meta charset=""utf-8"" />
<title>{t}</title>
<meta name=""description"" content=""{d}"" />
<meta property=""og:type"" content=""product"" />
<meta property=""og:site_name"" content=""The Auth Fit"" />
<meta property=""og:title"" content=""{t}"" />
<meta property=""og:description"" content=""{d}"" />
<meta property=""og:image"" content=""{i}"" />
<meta property=""og:url"" content=""{u}"" />
<meta name=""twitter:card"" content=""summary_large_image"" />
<meta name=""twitter:title"" content=""{t}"" />
<meta name=""twitter:description"" content=""{d}"" />
<meta name=""twitter:image"" content=""{i}"" />
<link rel=""canonical"" href=""{u}"" />
{jsonLd}
</head>
<body>
{bodyHtml}
</body>
</html>";
    }
}
