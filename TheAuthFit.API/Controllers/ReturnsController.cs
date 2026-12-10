using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Processing;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Customer-facing return/refund requests - covers both genuine faults ("this arrived
/// damaged") and general post-order queries, tied to a specific order line so both the
/// shopper and admin can see exactly which product/size/color it's about. Requires a
/// customer-scoped JWT (only the signed-in shopper's own orders are ever visible here).
/// </summary>
[ApiController]
[Route("api/returns")]
[Authorize(Policy = "CustomerOnly")]
public class ReturnsController : ControllerBase
{
    private const int MaxPhotosPerRequest = 4;
    private const long MaxPhotoSizeBytes = 8 * 1024 * 1024; // 8 MB
    private const int MaxPhotoDimensionPx = 1600; // long edge - these are evidence photos, not product catalog images
    private static readonly HashSet<string> AllowedPhotoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp"
    };

    private readonly ApplicationDbContext _db;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;
    public ReturnsController(ApplicationDbContext db, IWebHostEnvironment env, IConfiguration config)
    {
        _db = db; _env = env; _config = config;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>Order lines the signed-in shopper could file a return against.</summary>
    [HttpGet("returnable-items")]
    public async Task<IActionResult> ReturnableItems()
    {
        var userId = CurrentUserId;

        var items = await _db.OrderItems
            .Include(oi => oi.Order)
            .Where(oi => oi.Order!.UserId == userId && oi.Order.PaymentStatus == "SUCCESS")
            .OrderByDescending(oi => oi.Order!.PlacedAt)
            .Select(oi => new
            {
                oi.Id, oi.OrderId, OrderNumber = oi.Order!.OrderNumber, ProductName = oi.ProductNameSnapshot,
                Size = oi.SizeSnapshot, Color = oi.ColorSnapshot, oi.LineTotal, PlacedAt = oi.Order.PlacedAt,
                AlreadyRequested = _db.ReturnRequests.Any(r => r.OrderItemId == oi.Id),
                ProductId = _db.ProductVariants.Where(v => v.Id == oi.VariantId).Select(v => v.ProductId).FirstOrDefault(),
                VariantId = oi.VariantId
            })
            .ToListAsync();

        var dtos = items.Select(i => new ReturnableOrderItemDto(
            i.Id, i.OrderId, i.OrderNumber, i.ProductName, i.Size, i.Color, i.LineTotal, i.PlacedAt, i.AlreadyRequested,
            i.ProductId, i.VariantId));

        return Ok(dtos);
    }

    /// <summary>Other active variants of the same product as orderItemId's own variant, for the
    /// shopper to pick an exchange target from. Scoped to the signed-in shopper's own order item,
    /// same ownership check as everywhere else in this controller.</summary>
    [HttpGet("exchange-options/{orderItemId:guid}")]
    public async Task<IActionResult> ExchangeOptions(Guid orderItemId)
    {
        var orderItem = await _db.OrderItems.Include(oi => oi.Order)
            .FirstOrDefaultAsync(oi => oi.Id == orderItemId);
        if (orderItem is null || orderItem.Order!.UserId != CurrentUserId)
            return BadRequest(new { message = "Order item not found for this account." });

        var currentVariant = await _db.ProductVariants.FindAsync(orderItem.VariantId);
        if (currentVariant is null) return BadRequest(new { message = "Original variant no longer exists." });

        var options = await _db.ProductVariants
            .Include(v => v.SizeLookup).Include(v => v.ColorLookup)
            .Where(v => v.ProductId == currentVariant.ProductId && v.IsActive && v.Id != currentVariant.Id)
            .OrderBy(v => v.SizeLookup!.SortOrder).ThenBy(v => v.ColorLookup!.SortOrder)
            .Select(v => new ExchangeVariantOptionDto(v.Id, v.SizeLookup!.Label, v.ColorLookup!.Label, v.StockQty, v.AllowPreorder))
            .ToListAsync();

        return Ok(options);
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateReturnRequest req)
    {
        var userId = CurrentUserId;

        var orderItem = await _db.OrderItems.Include(oi => oi.Order)
            .FirstOrDefaultAsync(oi => oi.Id == req.OrderItemId && oi.OrderId == req.OrderId);

        if (orderItem is null || orderItem.Order!.UserId != userId)
            return BadRequest(new { message = "Order item not found for this account." });

        var alreadyExists = await _db.ReturnRequests.AnyAsync(r => r.OrderItemId == req.OrderItemId);
        if (alreadyExists)
            return BadRequest(new { message = "A return request already exists for this item." });

        // NOT_AS_DESCRIBED and CHANGED_MIND were dropped from the reason list (removed from
        // the dropdown too) - still accepted nowhere, but existing historic requests created
        // with those values are untouched and still display correctly in the admin grid.
        var validReasons = new[] { "FAULTY", "WRONG_ITEM", "WRONG_SIZE", "OTHER" };
        if (!validReasons.Contains(req.Reason))
            return BadRequest(new { message = "Invalid reason." });

        var type = req.Type == "EXCHANGE" ? "EXCHANGE" : "RETURN";

        string? exchangeSize = null, exchangeColor = null;
        if (type == "EXCHANGE")
        {
            if (req.ExchangeToVariantId is null)
                return BadRequest(new { message = "Choose a size/color to exchange into." });

            var currentVariant = await _db.ProductVariants.FindAsync(orderItem.VariantId);
            var targetVariant = await _db.ProductVariants
                .Include(v => v.SizeLookup).Include(v => v.ColorLookup)
                .FirstOrDefaultAsync(v => v.Id == req.ExchangeToVariantId);

            if (currentVariant is null || targetVariant is null || targetVariant.ProductId != currentVariant.ProductId || !targetVariant.IsActive)
                return BadRequest(new { message = "That exchange option isn't available for this item." });

            exchangeSize = targetVariant.SizeLookup?.Label;
            exchangeColor = targetVariant.ColorLookup?.Label;
        }

        var returnRequest = new ReturnRequest
        {
            OrderId = req.OrderId,
            OrderItemId = req.OrderItemId,
            UserId = userId,
            Reason = req.Reason,
            Description = req.Description,
            Type = type,
            ExchangeToVariantId = type == "EXCHANGE" ? req.ExchangeToVariantId : null,
            ExchangeToSizeSnapshot = exchangeSize,
            ExchangeToColorSnapshot = exchangeColor
        };

        _db.ReturnRequests.Add(returnRequest);
        await _db.SaveChangesAsync();

        return Ok(new { returnRequest.Id, message = type == "EXCHANGE" ? "Your exchange request has been submitted." : "Your return request has been submitted." });
    }

    /// <summary>
    /// Photo evidence for a return request (e.g. a faulty/damaged item, or proof the wrong
    /// size/color arrived) - uploaded after Create(), against the request's own id, so admin
    /// can see exactly what the shopper is describing instead of relying on text alone. Resized
    /// down (never up) to a 1600px long edge and re-encoded as JPEG - these are evidence
    /// photos, not product catalog images, so no multi-crop treatment like AdminUploadsController.
    /// </summary>
    [HttpPost("{id:guid}/photos")]
    [RequestSizeLimit(MaxPhotoSizeBytes)]
    public async Task<IActionResult> UploadPhoto(Guid id, IFormFile file)
    {
        var returnRequest = await _db.ReturnRequests.Include(r => r.Photos)
            .FirstOrDefaultAsync(r => r.Id == id && r.UserId == CurrentUserId);
        if (returnRequest is null) return NotFound();

        if (returnRequest.Photos.Count >= MaxPhotosPerRequest)
            return BadRequest(new { message = $"You can attach up to {MaxPhotosPerRequest} photos." });

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No file was uploaded." });
        if (file.Length > MaxPhotoSizeBytes)
            return BadRequest(new { message = "Photo must be 8 MB or smaller." });

        var extension = Path.GetExtension(file.FileName);
        if (!AllowedPhotoExtensions.Contains(extension))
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
            if (original.Width > MaxPhotoDimensionPx || original.Height > MaxPhotoDimensionPx)
            {
                original.Mutate(ctx => ctx.Resize(new ResizeOptions
                {
                    Mode = ResizeMode.Max, // scales down to fit within bounds, keeps aspect ratio, never crops evidence out
                    Size = new Size(MaxPhotoDimensionPx, MaxPhotoDimensionPx)
                }));
            }

            var webRoot = _env.WebRootPath ?? Path.Combine(_env.ContentRootPath, "wwwroot");
            var uploadDir = Path.Combine(webRoot, "uploads", "returns", id.ToString());
            Directory.CreateDirectory(uploadDir);

            var photoId = Guid.NewGuid();
            var fileName = $"{photoId}.jpg";
            await original.SaveAsJpegAsync(Path.Combine(uploadDir, fileName), new JpegEncoder { Quality = 85 });

            var publicBaseUrl = _config["PublicBaseUrl"];
            var baseUrl = string.IsNullOrWhiteSpace(publicBaseUrl)
                ? $"{Request.Scheme}://{Request.Host}"
                : publicBaseUrl.TrimEnd('/');
            var url = $"{baseUrl}/uploads/returns/{id}/{fileName}";

            _db.ReturnRequestPhotos.Add(new ReturnRequestPhoto
            {
                Id = photoId,
                ReturnRequestId = id,
                Url = url,
                SortOrder = returnRequest.Photos.Count
            });
            await _db.SaveChangesAsync();

            return Ok(new { url });
        }
    }

    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var userId = CurrentUserId;

        var requests = await _db.ReturnRequests
            .Include(r => r.OrderItem)
            .Include(r => r.Order)
            .Include(r => r.Photos)
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new ReturnRequestDto(
                r.Id, r.Order!.OrderNumber, r.OrderItem!.ProductNameSnapshot,
                r.OrderItem.SizeSnapshot, r.OrderItem.ColorSnapshot,
                r.Reason, r.Description, r.Status, r.CreatedAt,
                r.Photos.OrderBy(p => p.SortOrder).Select(p => p.Url).ToList(),
                r.PickupStatus, r.PickupAwbCode, r.PickupCourierName, r.PickupScheduledAt,
                r.Type, r.ExchangeToSizeSnapshot, r.ExchangeToColorSnapshot))
            .ToListAsync();

        return Ok(requests);
    }
}
