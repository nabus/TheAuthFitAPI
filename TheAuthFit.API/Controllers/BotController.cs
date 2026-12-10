using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Server-rendered, crawler-only HTML for the pages ShareController doesn't cover: the
/// homepage, the shop/category listing, the blog index, individual blog posts, the four policy
/// pages, the contact page, and the size guide. Same reasoning as ShareController's doc comment -
/// the storefront is a client-rendered Angular SPA with no server-side rendering, so these pages
/// need an equivalent prerendered version for search engines and AI crawlers that either don't
/// run JavaScript at all (GPTBot, ClaudeBot, PerplexityBot, CCBot) or are simply faster/more
/// reliably indexed when handed finished HTML (Googlebot, Bingbot). nginx routes only known bot
/// user-agents to these endpoints (see deployment-guide.md); a real visitor's browser always
/// gets the normal Angular app.
///
/// The four policy pages render from PolicyContent.cs rather than their own hand-typed copy -
/// see that file's doc comment for why. Contact and size-guide are small enough, and change
/// rarely enough, that they're just written out below; if their real Angular pages
/// (contact.component.ts, size-guide.component.ts) are ever reworded, update these to match.
/// </summary>
[ApiController]
[Route("api/bot")]
public class BotController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;
    public BotController(ApplicationDbContext db, IConfiguration config) { _db = db; _config = config; }

    private string SiteUrl => (_config["PublicBaseUrl"] ?? $"{Request.Scheme}://{Request.Host}").TrimEnd('/');
    private const string SiteDescription = "Gym wear, sportswear and gear built for how you actually train. Fabrics that hold up through every rep, sizing that doesn't lie.";
    private static readonly JsonSerializerOptions JsonOpts = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [HttpGet("home")]
    public async Task<IActionResult> Home()
    {
        var site = SiteUrl;
        var categories = await _db.Categories.Where(c => c.IsActive && c.ParentCategoryId == null)
            .OrderBy(c => c.Name).Select(c => new { c.Name, c.Slug }).ToListAsync();

        var featured = await _db.Products.Where(p => p.IsActive)
            .OrderByDescending(p => p.CreatedAt).Take(12)
            .Select(p => new
            {
                p.Name,
                p.Slug,
                Price = p.DiscountPrice ?? p.BasePrice,
                Image = p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
            })
            .ToListAsync();

        var orgJsonLd = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Organization",
            ["name"] = "The Auth Fit",
            ["url"] = $"{site}/",
            ["logo"] = $"{site}/assets/brand/logo-black.png"
        };
        var websiteJsonLd = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "WebSite",
            ["name"] = "The Auth Fit",
            ["url"] = $"{site}/",
            ["potentialAction"] = new Dictionary<string, object?>
            {
                ["@type"] = "SearchAction",
                ["target"] = $"{site}/shop?search={{search_term_string}}",
                ["query-input"] = "required name=search_term_string"
            }
        };
        var jsonLd = $"<script type=\"application/ld+json\">{JsonSerializer.Serialize(orgJsonLd, JsonOpts)}</script>\n" +
                     $"<script type=\"application/ld+json\">{JsonSerializer.Serialize(websiteJsonLd, JsonOpts)}</script>";

        var sb = new StringBuilder();
        sb.Append("<h1>The Auth Fit</h1>\n<p>").Append(WebUtility.HtmlEncode(SiteDescription)).Append("</p>\n");
        sb.Append("<nav><ul>\n");
        foreach (var c in categories)
            sb.Append("<li><a href=\"/shop?category=").Append(WebUtility.UrlEncode(c.Slug)).Append("\">")
              .Append(WebUtility.HtmlEncode(c.Name)).Append("</a></li>\n");
        sb.Append("<li><a href=\"/blog\">Journal</a></li>\n</ul></nav>\n");
        sb.Append("<h2>Latest arrivals</h2>\n<ul>\n");
        foreach (var p in featured)
            sb.Append("<li><a href=\"/product/").Append(WebUtility.UrlEncode(p.Slug)).Append("\">")
              .Append(WebUtility.HtmlEncode(p.Name)).Append("</a> - ₹").Append(p.Price.ToString("0")).Append("</li>\n");
        sb.Append("</ul>\n");

        return Content(BuildHtml("The Auth Fit | Gym Wear & Sportswear Built to Train In", SiteDescription, $"{site}/assets/brand/logo-black.png", $"{site}/", sb.ToString(), jsonLd), "text/html");
    }

    [HttpGet("shop")]
    public async Task<IActionResult> Shop([FromQuery] string? category, [FromQuery] string? search)
    {
        var site = SiteUrl;
        var query = _db.Products.Where(p => p.IsActive);
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(p => p.Categories.Any(c => c.Slug == category));
        if (!string.IsNullOrWhiteSpace(search)) query = query.Where(p => EF.Functions.ILike(p.Name, $"%{search}%"));

        var categoryName = string.IsNullOrWhiteSpace(category) ? null
            : await _db.Categories.Where(c => c.Slug == category).Select(c => c.Name).FirstOrDefaultAsync();

        var products = await query.OrderByDescending(p => p.CreatedAt).Take(60)
            .Select(p => new
            {
                p.Name,
                p.Slug,
                Price = p.DiscountPrice ?? p.BasePrice,
                Image = p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
            })
            .ToListAsync();

        var pageTitle = categoryName is not null ? $"{categoryName} | The Auth Fit" : "Shop | The Auth Fit";
        var pageUrl = categoryName is not null ? $"{site}/shop?category={category}" : $"{site}/shop";
        var description = categoryName is not null
            ? $"Shop {categoryName} at The Auth Fit. {SiteDescription}"
            : $"Shop all at The Auth Fit. {SiteDescription}";

        var itemListJsonLd = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "ItemList",
            ["itemListElement"] = products.Select((p, i) => new Dictionary<string, object?>
            {
                ["@type"] = "ListItem",
                ["position"] = i + 1,
                ["url"] = $"{site}/product/{p.Slug}"
            }).ToArray()
        };
        var jsonLd = $"<script type=\"application/ld+json\">{JsonSerializer.Serialize(itemListJsonLd, JsonOpts)}</script>";

        var sb = new StringBuilder();
        sb.Append("<nav><a href=\"/\">Home</a> &rsaquo; Shop").Append(categoryName is not null ? " &rsaquo; " + WebUtility.HtmlEncode(categoryName) : "").Append("</nav>\n");
        sb.Append("<h1>").Append(WebUtility.HtmlEncode(categoryName ?? "Shop")).Append("</h1>\n<ul>\n");
        foreach (var p in products)
            sb.Append("<li><a href=\"/product/").Append(WebUtility.UrlEncode(p.Slug)).Append("\">")
              .Append(WebUtility.HtmlEncode(p.Name)).Append("</a> - ₹").Append(p.Price.ToString("0")).Append("</li>\n");
        sb.Append("</ul>\n");

        var image = $"{site}/assets/brand/logo-black.png";
        return Content(BuildHtml(pageTitle, description, image, pageUrl, sb.ToString(), jsonLd), "text/html");
    }

    [HttpGet("blog")]
    public async Task<IActionResult> Blog()
    {
        var site = SiteUrl;
        var posts = await _db.BlogPosts.Where(b => b.Status == "PUBLISHED")
            .OrderByDescending(b => b.PublishedAt)
            .Select(b => new { b.Title, b.Slug, b.Excerpt, b.CoverImageUrl, b.PublishedAt })
            .ToListAsync();

        var sb = new StringBuilder();
        sb.Append("<nav><a href=\"/\">Home</a> &rsaquo; Journal</nav>\n<h1>Journal</h1>\n<ul>\n");
        foreach (var p in posts)
        {
            sb.Append("<li><a href=\"/blog/").Append(WebUtility.UrlEncode(p.Slug)).Append("\">")
              .Append(WebUtility.HtmlEncode(p.Title)).Append("</a>");
            if (!string.IsNullOrWhiteSpace(p.Excerpt)) sb.Append(" - ").Append(WebUtility.HtmlEncode(p.Excerpt));
            sb.Append("</li>\n");
        }
        sb.Append("</ul>\n");

        var image = $"{site}/assets/brand/logo-black.png";
        return Content(BuildHtml("Journal | The Auth Fit", "Styling notes, fit guides and lookbooks from The Auth Fit.", image, $"{site}/blog", sb.ToString()), "text/html");
    }

    [HttpGet("blog/{slug}")]
    public async Task<IActionResult> BlogDetail(string slug)
    {
        var site = SiteUrl;
        var post = await _db.BlogPosts.Where(b => b.Slug == slug && b.Status == "PUBLISHED")
            .Select(b => new { b.Title, b.Excerpt, b.Body, b.CoverImageUrl, b.AuthorName, b.PublishedAt, b.UpdatedAt })
            .FirstOrDefaultAsync();

        var pageUrl = $"{site}/blog/{slug}";
        var defaultImage = $"{site}/assets/brand/logo-black.png";

        if (post is null)
        {
            return Content(BuildHtml("The Auth Fit Journal", SiteDescription, defaultImage, $"{site}/blog",
                "<h1>The Auth Fit Journal</h1><p><a href=\"/blog\">Browse the journal &rarr;</a></p>"), "text/html");
        }

        var description = !string.IsNullOrWhiteSpace(post.Excerpt)
            ? post.Excerpt
            : (post.Body.Length > 200 ? post.Body[..200] + "..." : post.Body);
        var image = ToAbsolute(post.CoverImageUrl) ?? defaultImage;

        var articleJsonLd = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "Article",
            ["headline"] = post.Title,
            ["image"] = image,
            ["datePublished"] = (post.PublishedAt ?? post.UpdatedAt).ToString("o"),
            ["dateModified"] = post.UpdatedAt.ToString("o"),
            ["author"] = new Dictionary<string, object?> { ["@type"] = "Person", ["name"] = post.AuthorName ?? "The Auth Fit" },
            ["publisher"] = new Dictionary<string, object?>
            {
                ["@type"] = "Organization", ["name"] = "The Auth Fit",
                ["logo"] = new Dictionary<string, object?> { ["@type"] = "ImageObject", ["url"] = defaultImage }
            }
        };
        var jsonLd = $"<script type=\"application/ld+json\">{JsonSerializer.Serialize(articleJsonLd, JsonOpts)}</script>";

        // Body is already stored as HTML (it's authored in the admin's rich-text editor), so it
        // can be dropped straight into the page rather than re-escaped - this is the one field
        // on this whole endpoint that is intentionally not HTML-encoded.
        var sb = new StringBuilder();
        sb.Append("<nav><a href=\"/\">Home</a> &rsaquo; <a href=\"/blog\">Journal</a> &rsaquo; ").Append(WebUtility.HtmlEncode(post.Title)).Append("</nav>\n");
        sb.Append("<article>\n<h1>").Append(WebUtility.HtmlEncode(post.Title)).Append("</h1>\n");
        if (!string.IsNullOrWhiteSpace(post.AuthorName)) sb.Append("<p>By ").Append(WebUtility.HtmlEncode(post.AuthorName)).Append("</p>\n");
        sb.Append(post.Body).Append("\n</article>\n");

        return Content(BuildHtml($"{post.Title} | The Auth Fit", description!, image, pageUrl, sb.ToString(), jsonLd), "text/html");
    }

    [HttpGet("shipping-policy")]
    public IActionResult ShippingPolicy() => PolicyPage(PolicyContent.Shipping);

    [HttpGet("returns-policy")]
    public IActionResult ReturnsPolicy() => PolicyPage(PolicyContent.Returns);

    [HttpGet("privacy-policy")]
    public IActionResult PrivacyPolicy() => PolicyPage(PolicyContent.Privacy);

    [HttpGet("terms")]
    public IActionResult Terms() => PolicyPage(PolicyContent.Terms);

    private IActionResult PolicyPage(PolicyContent.Policy policy)
    {
        var site = SiteUrl;
        var pageUrl = $"{site}/{policy.Slug}";

        var sb = new StringBuilder();
        sb.Append("<nav><a href=\"/\">Home</a> &rsaquo; ").Append(WebUtility.HtmlEncode(policy.Title)).Append("</nav>\n");
        sb.Append("<h1>").Append(WebUtility.HtmlEncode(policy.Title)).Append("</h1>\n");
        sb.Append("<p><em>").Append(WebUtility.HtmlEncode(policy.Updated)).Append("</em></p>\n");
        foreach (var section in policy.Sections)
        {
            sb.Append("<h2>").Append(WebUtility.HtmlEncode(section.Heading)).Append("</h2>\n");
            foreach (var para in section.Body)
                sb.Append("<p>").Append(WebUtility.HtmlEncode(para)).Append("</p>\n");
        }

        var jsonLd = BuildWebPageJsonLd(policy.Title, pageUrl);
        return Content(BuildHtml($"{policy.Title} | The Auth Fit", $"{policy.Title} for The Auth Fit.", $"{site}/assets/brand/logo-black.png", pageUrl, sb.ToString(), jsonLd), "text/html");
    }

    [HttpGet("contact")]
    public IActionResult Contact()
    {
        var site = SiteUrl;
        var pageUrl = $"{site}/contact";
        var description = "Questions about an order, sizing, or anything else - get in touch with The Auth Fit.";

        var sb = new StringBuilder();
        sb.Append("<nav><a href=\"/\">Home</a> &rsaquo; Contact us</nav>\n");
        sb.Append("<h1>Contact us</h1>\n");
        sb.Append("<p>Questions about an order, sizing, or anything else - send us a message and we'll get back to you by email, usually within a day. For order status or returns, our Fitzy chat assistant can often answer right away.</p>\n");
        sb.Append("<p>Prefer email? Write to us directly at <a href=\"mailto:support@theauthfit.com\">support@theauthfit.com</a>.</p>\n");

        var jsonLd = BuildWebPageJsonLd("Contact us", pageUrl);
        return Content(BuildHtml("Contact us | The Auth Fit", description, $"{site}/assets/brand/logo-black.png", pageUrl, sb.ToString(), jsonLd), "text/html");
    }

    [HttpGet("size-guide")]
    public IActionResult SizeGuide()
    {
        var site = SiteUrl;
        var pageUrl = $"{site}/size-guide";
        var description = "Chest, length and shoulder measurements in cm and inches for The Auth Fit's tops, sizes S to XXL.";

        (string Size, string Chest, string Length, string Shoulder)[] cm =
        {
            ("S", "91-96", "68", "43"), ("M", "97-102", "70", "45"), ("L", "103-108", "72", "47"),
            ("XL", "109-114", "74", "49"), ("XXL", "115-121", "76", "51")
        };
        (string Size, string Chest, string Length, string Shoulder)[] inches =
        {
            ("S", "36-38", "27", "17"), ("M", "38-40", "27.5", "17.7"), ("L", "40-42", "28.3", "18.5"),
            ("XL", "43-45", "29.1", "19.3"), ("XXL", "45-48", "30", "20")
        };

        void Table(StringBuilder b, string heading, (string Size, string Chest, string Length, string Shoulder)[] rows)
        {
            b.Append("<h2>").Append(WebUtility.HtmlEncode(heading)).Append("</h2>\n<table>\n");
            b.Append("<tr><th>Size</th><th>Chest</th><th>Length</th><th>Shoulder</th></tr>\n");
            foreach (var r in rows)
                b.Append($"<tr><td>{r.Size}</td><td>{r.Chest}</td><td>{r.Length}</td><td>{r.Shoulder}</td></tr>\n");
            b.Append("</table>\n");
        }

        var sb = new StringBuilder();
        sb.Append("<nav><a href=\"/\">Home</a> &rsaquo; Size guide</nav>\n");
        sb.Append("<h1>Size guide</h1>\n");
        sb.Append("<p>A general guide for our tops (t-shirts, shirts, sweatshirts). Measurements can vary slightly by style - check the specific product page for any notes on fit (slim/regular/oversized).</p>\n");
        sb.Append("<h2>How to measure yourself</h2>\n<ul>\n");
        sb.Append("<li>Chest - wrap the tape around the fullest part of your chest, under the arms.</li>\n");
        sb.Append("<li>Length - measure from the highest point of the shoulder down to where you want the hem to fall.</li>\n");
        sb.Append("<li>Shoulder - measure straight across the back, from the edge of one shoulder to the other.</li>\n");
        sb.Append("</ul>\n");
        Table(sb, "Tops - centimeters", cm);
        Table(sb, "Tops - inches", inches);
        sb.Append("<h2>Still not sure?</h2>\n<p>If you're between two sizes, size up for a relaxed fit or size down for a closer one. You can also ask Fitzy (our chat assistant) or <a href=\"/contact\">contact us</a> and we'll help you pick.</p>\n");

        var jsonLd = BuildWebPageJsonLd("Size guide", pageUrl);
        return Content(BuildHtml("Size guide | The Auth Fit", description, $"{site}/assets/brand/logo-black.png", pageUrl, sb.ToString(), jsonLd), "text/html");
    }

    private static string BuildWebPageJsonLd(string title, string pageUrl)
    {
        var webPageJsonLd = new Dictionary<string, object?>
        {
            ["@context"] = "https://schema.org",
            ["@type"] = "WebPage",
            ["name"] = title,
            ["url"] = pageUrl
        };
        return $"<script type=\"application/ld+json\">{JsonSerializer.Serialize(webPageJsonLd, JsonOpts)}</script>";
    }

    private string? ToAbsolute(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return url;
        return $"{SiteUrl}/{url.TrimStart('/')}";
    }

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
<meta property=""og:type"" content=""website"" />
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
