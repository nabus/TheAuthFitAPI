using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Server-rendered, crawler-only HTML for the pages ShareController doesn't cover: the
/// homepage, the shop/category listing, the blog index, and individual blog posts. Same
/// reasoning as ShareController's doc comment - the storefront is a client-rendered Angular SPA
/// with no server-side rendering, so these pages need an equivalent prerendered version for
/// search engines and AI crawlers that either don't run JavaScript at all (GPTBot, ClaudeBot,
/// PerplexityBot, CCBot) or are simply faster/more reliably indexed when handed finished HTML
/// (Googlebot, Bingbot). nginx routes only known bot user-agents to these endpoints (see
/// deployment-guide.md); a real visitor's browser always gets the normal Angular app.
/// </summary>
[ApiController]
[Route("api/bot")]
public class BotController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;
    public BotController(ApplicationDbContext db, IConfiguration config) { _db = db; _config = config; }

    private string SiteUrl => (_config["PublicBaseUrl"] ?? $"{Request.Scheme}://{Request.Host}").TrimEnd('/');
    private const string SiteDescription = "Considered basics, made to actually fit. Fabrics that hold their shape, sizing that doesn't lie.";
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

        return Content(BuildHtml("The Auth Fit | Considered basics, made to actually fit", SiteDescription, $"{site}/assets/brand/logo-black.png", $"{site}/", sb.ToString(), jsonLd), "text/html");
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
