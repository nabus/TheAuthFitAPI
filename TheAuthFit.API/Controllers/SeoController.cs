using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// SEO infrastructure that has to come from live data rather than a static file: the sitemap
/// needs every active product/category/published blog post's real slug and last-modified date,
/// which only the database knows. llms.txt used to be a static file hand-written once and never
/// revisited - now it's generated here from PolicyContent.cs (the same canonical policy source
/// ClaudeChatService and BotController use), so a shipping/returns/privacy/terms edit shows up
/// here automatically instead of silently going stale. robots.txt remains a plain static file
/// (see src/robots.txt in the frontend repo) since it has no content that actually changes -
/// its "Sitemap:" line points at this endpoint.
/// </summary>
[ApiController]
[Route("api")]
public class SeoController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;
    public SeoController(ApplicationDbContext db, IConfiguration config) { _db = db; _config = config; }

    private string SiteUrl => (_config["PublicBaseUrl"] ?? $"{Request.Scheme}://{Request.Host}").TrimEnd('/');

    [HttpGet("sitemap.xml")]
    public async Task<IActionResult> Sitemap()
    {
        var site = SiteUrl;
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n");

        void Url(string loc, DateTime? lastMod = null, string changefreq = "weekly", string priority = "0.5")
        {
            sb.Append("  <url>\n");
            sb.Append($"    <loc>{System.Net.WebUtility.HtmlEncode(loc)}</loc>\n");
            if (lastMod.HasValue) sb.Append($"    <lastmod>{lastMod.Value:yyyy-MM-dd}</lastmod>\n");
            sb.Append($"    <changefreq>{changefreq}</changefreq>\n");
            sb.Append($"    <priority>{priority}</priority>\n");
            sb.Append("  </url>\n");
        }

        // Static top-level pages - hand-maintained since there are few of them and they rarely
        // change; a new one just needs a line added here.
        Url($"{site}/", changefreq: "daily", priority: "1.0");
        Url($"{site}/shop", changefreq: "daily", priority: "0.9");
        Url($"{site}/blog", changefreq: "daily", priority: "0.7");
        Url($"{site}/contact", priority: "0.3");
        Url($"{site}/size-guide", priority: "0.3");
        Url($"{site}/shipping-policy", priority: "0.2");
        Url($"{site}/returns-policy", priority: "0.2");
        Url($"{site}/privacy-policy", priority: "0.2");
        Url($"{site}/terms", priority: "0.2");

        var categories = await _db.Categories.Where(c => c.IsActive).Select(c => c.Slug).ToListAsync();
        foreach (var slug in categories) Url($"{site}/shop?category={slug}", changefreq: "daily", priority: "0.7");

        var products = await _db.Products.Where(p => p.IsActive)
            .Select(p => new { p.Slug, p.UpdatedAt }).ToListAsync();
        foreach (var p in products) Url($"{site}/product/{p.Slug}", p.UpdatedAt, "weekly", "0.8");

        var posts = await _db.BlogPosts.Where(b => b.Status == "PUBLISHED")
            .Select(b => new { b.Slug, b.UpdatedAt }).ToListAsync();
        foreach (var b in posts) Url($"{site}/blog/{b.Slug}", b.UpdatedAt, "monthly", "0.6");

        sb.Append("</urlset>\n");
        return Content(sb.ToString(), "application/xml");
    }

    [HttpGet("llms.txt")]
    public IActionResult Llms()
    {
        var site = SiteUrl;
        var sb = new StringBuilder();
        sb.Append("# The Auth Fit\n\n");
        sb.Append("> Gym wear, sportswear and gear built for how you actually train. Fabrics that hold up through every rep, sizing that doesn't lie.\n\n");
        sb.Append("The Auth Fit is an Indian gym wear and sportswear e-commerce store selling training-ready ");
        sb.Append("basics - gym wear, sportswear, yoga wear, and gear and accessories cut to fit the way they're sized.\n\n");

        sb.Append("## Browsing\n");
        sb.Append($"- Shop the full catalogue: {site}/shop\n");
        sb.Append($"- Browse by type: {site}/shop?type=<slug> - gym-wear, sportswear, yoga, gear-accessories\n");
        sb.Append($"- Browse by category: {site}/shop?category=<slug> - men, women, unisex, accessories\n");
        sb.Append($"- A specific product: {site}/product/<slug>\n");
        sb.Append($"- Gift cards: {site}/gift-cards\n");
        sb.Append($"- Journal (training notes, fit guides): {site}/blog\n\n");

        sb.Append("## Sizing\n");
        sb.Append($"Full chest/length/shoulder measurements (cm and inches) for sizes S-XXL are at {site}/size-guide. ");
        sb.Append("If you're between two sizes: size up for a relaxed fit, size down for a closer one.\n\n");

        foreach (var policy in PolicyContent.All)
        {
            sb.Append($"## {policy.Title}\n");
            foreach (var section in policy.Sections)
            {
                sb.Append($"- {section.Heading}: {string.Join(" ", section.Body)}\n");
            }
            sb.Append($"Full page: {site}/{policy.Slug}\n\n");
        }

        sb.Append("## Contact\n");
        sb.Append("Questions about an order, sizing, or anything else: email support@theauthfit.com, ");
        sb.Append($"use the contact form at {site}/contact, or ask \"Fitzy\", the storefront chat assistant, ");
        sb.Append("which can look up live order status and product stock/pricing.\n");

        return Content(sb.ToString(), "text/plain");
    }
}
