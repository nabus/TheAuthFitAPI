using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Accepts a product photo upload and generates three purpose-built crops from it, rather
/// than storing one raw file and hoping every UI spot happens to look right with it:
///   - "card"   800x1000 (4:5 portrait) - product grid cards on Home/Shop. The theme's own
///              card CSS (.tp-product-thumb-2 img) sets no fixed height or object-fit at
///              all, so an uncropped photo would give every card a different height
///              depending on whatever ratio the admin uploaded.
///   - "detail" 1200x1200 (square)      - product detail page main image + gallery.
///   - "thumb"  300x300 (square)        - gallery thumbnail strip, admin preview tile.
/// Each crop uses ImageSharp's ResizeMode.Crop, which center-crops to the exact target
/// ratio (not just bounds-checks like Mode.Max), so nothing gets stretched or distorted -
/// only cropped and resized. Files are saved under wwwroot/uploads/products/{id}/ and
/// served as static files - see Program.cs's app.UseStaticFiles() call. For production at
/// real scale, swap the save step below for calls to S3/Azure Blob/Cloudinary (most of
/// which can generate these same variants server-side too) - nothing else in the app
/// needs to change, since callers only ever see the returned URLs.
/// </summary>
[ApiController]
[Route("api/admin/uploads")]
[Authorize(Policy = "AdminOnly")]
public class AdminUploadsController : ControllerBase
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp"
        // .gif intentionally excluded: product photos are never legitimately GIFs, and
        // ImageSharp's GIF decoder has been the source of every publicly known
        // vulnerability in this library to date - not accepting the format at all removes
        // that entire attack surface, on top of staying updated to a patched version.
    };

    private const long MaxUploadSizeBytes = 8 * 1024 * 1024;  // 8 MB - hard ceiling before any processing
    private const int MinDimensionPx = 500;                    // reject source photos smaller than this
    private const double NonSquareWarningRatio = 1.4;          // width:height beyond this gets flagged (not blocked)

    // width, height, per named variant
    private static readonly (string Name, int Width, int Height)[] Variants =
    {
        ("card", 800, 1000),
        ("detail", 1200, 1200),
        ("thumb", 300, 300)
    };

    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;

    public AdminUploadsController(IWebHostEnvironment env, IConfiguration config)
    {
        _env = env;
        _config = config;
    }

    [HttpPost("product-image")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> UploadProductImage(IFormFile file)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file was uploaded." });

        if (file.Length > MaxUploadSizeBytes)
            return BadRequest(new { message = "Image must be 8 MB or smaller." });

        var extension = Path.GetExtension(file.FileName);
        if (!AllowedExtensions.Contains(extension))
            return BadRequest(new { message = "Only JPG, PNG, or WEBP images are allowed." });

        Image original;
        try
        {
            using var inputStream = file.OpenReadStream();
            original = await Image.LoadAsync(inputStream);
        }
        catch (UnknownImageFormatException)
        {
            return BadRequest(new { message = "That file isn't a readable image - it may be corrupted or not actually a photo." });
        }

        using (original)
        {
            if (original.Width < MinDimensionPx || original.Height < MinDimensionPx)
            {
                return BadRequest(new
                {
                    message = $"Image is too small ({original.Width}x{original.Height}px). " +
                              $"Please upload a photo at least {MinDimensionPx}x{MinDimensionPx}px so it stays sharp once cropped."
                });
            }

            var aspectRatio = (double)Math.Max(original.Width, original.Height) / Math.Min(original.Width, original.Height);
            var aspectWarning = aspectRatio > NonSquareWarningRatio
                ? "This photo is noticeably non-square - the automatic crops below may cut off more than expected. Consider a photo closer to square/portrait."
                : null;

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var imageId = Guid.NewGuid();
            var uploadDir = Path.Combine(webRoot, "uploads", "products", imageId.ToString());
            Directory.CreateDirectory(uploadDir);

            var publicBaseUrl = _config["PublicBaseUrl"];
            var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
                ? $"{Request.Scheme}://{Request.Host}"
                : publicBaseUrl.TrimEnd('/');

            var urls = new Dictionary<string, string>();

            foreach (var (name, width, height) in Variants)
            {
                using var clone = original.Clone(ctx => ctx.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Crop,     // center-crops to exactly width x height - never stretches
                    Size = new Size(width, height),
                    Position = AnchorPositionMode.Center
                }));

                var fileName = $"{name}.jpg";
                var fullPath = Path.Combine(uploadDir, fileName);
                await clone.SaveAsJpegAsync(fullPath, new JpegEncoder { Quality = 85 });

                urls[name] = $"{baseUrl}/uploads/products/{imageId}/{fileName}";
            }

            return Ok(new
            {
                cardUrl = urls["card"],
                detailUrl = urls["detail"],
                thumbUrl = urls["thumb"],
                width = original.Width,
                height = original.Height,
                warning = aspectWarning
            });
        }
    }

    // width, height, per named variant - wide 16:9 for a hero cover image, plus a smaller
    // thumb for list cards (AdminBlogController/BlogController).
    private static readonly (string Name, int Width, int Height)[] BlogVariants =
    {
        ("cover", 1600, 900),
        ("thumb", 600, 400)
    };

    [HttpPost("blog-image")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> UploadBlogImage(IFormFile file)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file was uploaded." });

        if (file.Length > MaxUploadSizeBytes)
            return BadRequest(new { message = "Image must be 8 MB or smaller." });

        var extension = Path.GetExtension(file.FileName);
        if (!AllowedExtensions.Contains(extension))
            return BadRequest(new { message = "Only JPG, PNG, or WEBP images are allowed." });

        Image original;
        try
        {
            using var inputStream = file.OpenReadStream();
            original = await Image.LoadAsync(inputStream);
        }
        catch (UnknownImageFormatException)
        {
            return BadRequest(new { message = "That file isn't a readable image - it may be corrupted or not actually a photo." });
        }

        using (original)
        {
            if (original.Width < MinDimensionPx || original.Height < MinDimensionPx)
            {
                return BadRequest(new
                {
                    message = $"Image is too small ({original.Width}x{original.Height}px). " +
                              $"Please upload a photo at least {MinDimensionPx}x{MinDimensionPx}px so it stays sharp once cropped."
                });
            }

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var imageId = Guid.NewGuid();
            var uploadDir = Path.Combine(webRoot, "uploads", "blog", imageId.ToString());
            Directory.CreateDirectory(uploadDir);

            var publicBaseUrl = _config["PublicBaseUrl"];
            var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
                ? $"{Request.Scheme}://{Request.Host}"
                : publicBaseUrl.TrimEnd('/');

            var urls = new Dictionary<string, string>();
            foreach (var (name, width, height) in BlogVariants)
            {
                using var clone = original.Clone(ctx => ctx.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Crop,
                    Size = new Size(width, height),
                    Position = AnchorPositionMode.Center
                }));

                var fileName = $"{name}.jpg";
                var fullPath = Path.Combine(uploadDir, fileName);
                await clone.SaveAsJpegAsync(fullPath, new JpegEncoder { Quality = 85 });
                urls[name] = $"{baseUrl}/uploads/blog/{imageId}/{fileName}";
            }

            return Ok(new { coverUrl = urls["cover"], thumbUrl = urls["thumb"] });
        }
    }

    private const int ContentImageMaxWidth = 1400;

    /// <summary>Uploads a photo to be inserted inline in a blog post's rich-text body (see
    /// AdminBlogEditorComponent's toolbar). Unlike the cover/card/detail variants above, this
    /// never crops - a photo dropped into running text should keep its own aspect ratio - it
    /// only scales down if wider than ContentImageMaxWidth, to keep page weight reasonable; a
    /// smaller source image is kept as-is rather than upscaled.</summary>
    [HttpPost("blog-content-image")]
    [RequestSizeLimit(MaxUploadSizeBytes)]
    public async Task<IActionResult> UploadBlogContentImage(IFormFile file)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file was uploaded." });

        if (file.Length > MaxUploadSizeBytes)
            return BadRequest(new { message = "Image must be 8 MB or smaller." });

        var extension = Path.GetExtension(file.FileName);
        if (!AllowedExtensions.Contains(extension))
            return BadRequest(new { message = "Only JPG, PNG, or WEBP images are allowed." });

        Image original;
        try
        {
            using var inputStream = file.OpenReadStream();
            original = await Image.LoadAsync(inputStream);
        }
        catch (UnknownImageFormatException)
        {
            return BadRequest(new { message = "That file isn't a readable image - it may be corrupted or not actually a photo." });
        }

        using (original)
        {
            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var imageId = Guid.NewGuid();
            var uploadDir = Path.Combine(webRoot, "uploads", "blog-content", imageId.ToString());
            Directory.CreateDirectory(uploadDir);

            var publicBaseUrl = _config["PublicBaseUrl"];
            var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
                ? $"{Request.Scheme}://{Request.Host}"
                : publicBaseUrl.TrimEnd('/');

            using var clone = original.Width > ContentImageMaxWidth
                ? original.Clone(ctx =>
                {
                    var scale = (double)ContentImageMaxWidth / original.Width;
                    var targetHeight = Math.Max(1, (int)Math.Round(original.Height * scale));
                    ctx.Resize(ContentImageMaxWidth, targetHeight);
                })
                : original.Clone(ctx => { }); // no resize needed - already within the max width

            const string fileName = "image.jpg";
            var fullPath = Path.Combine(uploadDir, fileName);
            await clone.SaveAsJpegAsync(fullPath, new JpegEncoder { Quality = 85 });

            return Ok(new { url = $"{baseUrl}/uploads/blog-content/{imageId}/{fileName}" });
        }
    }
}
