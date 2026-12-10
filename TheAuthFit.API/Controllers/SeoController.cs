using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// SEO infrastructure that has to come from live data rather than a static file: the sitemap
/// needs every active product/category/published blog post's real slug and last-modified date,
/// which only the database knows. robots.txt and llms.txt, by contrast, are static content and
/// are served as plain files from the Angular build (see src/robots.txt, src/llms.txt in the
/// frontend repo) - robots.txt's "Sitemap:" line points at this endpoint.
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
}
