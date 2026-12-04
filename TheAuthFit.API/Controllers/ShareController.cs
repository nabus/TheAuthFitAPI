using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Serves a tiny, crawler-only HTML page carrying per-product Open Graph tags (title + the
/// product's own photo), for link previews in WhatsApp/Telegram/Facebook/etc. This exists
/// because the storefront is a client-rendered Angular SPA with no server-side rendering, so
/// those crawlers - which don't execute JavaScript - would otherwise only ever see the
/// site-wide default tags baked into index.html (the logo), regardless of which product link
/// was actually shared.
///
/// nginx is configured (see deployment-guide.md) to route ONLY requests from known crawler
/// user-agents hitting /product/:slug to this endpoint - a real visitor's browser still gets
/// the normal Angular app untouched. So this page's only real job is to be correct for a bot
/// that reads a handful of meta tags and leaves; it's not meant to be a usable page, hence the
/// auto-refresh redirect below for the rare case a real person lands here anyway (a UA string
/// that happens to match, a proxy misconfiguration, etc) - they're bounced straight to the real
/// product page rather than left looking at a bare meta-tag stub.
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

    private const string DefaultDescription = "Considered basics, made to actually fit. Fabrics that hold their shape, sizing that doesn't lie.";

    [HttpGet("product/{slug}")]
    public async Task<IActionResult> Product(string slug)
    {
        var p = await _db.Products
            .Include(x => x.Images)
            .Where(x => x.Slug == slug && x.IsActive)
            .Select(x => new
            {
                x.Name,
                x.Description,
                Price = x.DiscountPrice ?? x.BasePrice,
                ImageUrl = x.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                    ?? x.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
            })
            .FirstOrDefaultAsync();

        var pageUrl = $"{SiteUrl}/product/{slug}";
        var defaultImage = $"{SiteUrl}/assets/brand/logo-black.png";

        // A dead link (product deleted/deactivated since it was shared) still gets a usable
        // preview - the site-wide default - rather than an empty/broken-looking card, and the
        // redirect still sends a real visitor into the app rather than a 404 stub.
        if (p is null)
        {
            return Content(BuildHtml("The Auth Fit | TFA", DefaultDescription, defaultImage, $"{SiteUrl}/"), "text/html");
        }

        var title = $"{p.Name} | The Auth Fit";
        var description = !string.IsNullOrWhiteSpace(p.Description)
            ? (p.Description.Length > 200 ? p.Description[..200].TrimEnd() + "..." : p.Description)
            : $"{p.Name} - ₹{p.Price:0} at The Auth Fit.";
        // Product image URLs in the DB are stored relative (e.g. "/uploads/products/.../card.jpg"),
        // not absolute like AdminUploadsController's own output - OG crawlers require an absolute
        // URL to actually fetch the image, so make sure it is one before handing it to the HTML.
        var image = ToAbsolute(p.ImageUrl) ?? defaultImage;

        return Content(BuildHtml(title, description, image, pageUrl), "text/html");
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

    private static string BuildHtml(string title, string description, string imageUrl, string pageUrl)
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
<meta http-equiv=""refresh"" content=""0; url={u}"" />
</head>
<body>
<p>Redirecting to <a href=""{u}"">{t}</a>&hellip;</p>
</body>
</html>";
    }
}
