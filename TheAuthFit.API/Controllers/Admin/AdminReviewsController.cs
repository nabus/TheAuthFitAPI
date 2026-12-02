using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>Moderation: see every review, hide/show one (hidden reviews drop out of the public
/// list and rating average), or delete it permanently.</summary>
[ApiController]
[Route("api/admin/reviews")]
[Authorize(Policy = "AdminOnly")]
public class AdminReviewsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public AdminReviewsController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? rating, [FromQuery] bool? isVisible, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = from r in _db.ProductReviews
                     join p in _db.Products on r.ProductId equals p.Id
                     join u in _db.Users on r.UserId equals u.Id
                     select new
                     {
                         r.Id, ProductName = p.Name, ProductSlug = p.Slug, u.FullName, u.Phone,
                         r.Rating, r.Comment, r.IsVisible, r.CreatedAt,
                         Images = r.Images.OrderBy(i => i.SortOrder).Select(i => new ReviewImageDto(i.ImageUrl, i.ThumbUrl)).ToList()
                     };

        if (rating.HasValue) query = query.Where(r => r.Rating == rating.Value);
        if (isVisible.HasValue) query = query.Where(r => r.IsVisible == isVisible.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(r => r.ProductName.ToLower().Contains(term)
                || (r.FullName != null && r.FullName.ToLower().Contains(term))
                || r.Phone.ToLower().Contains(term));
        }

        var totalCount = await query.CountAsync();
        var rows = await query.OrderByDescending(r => r.CreatedAt)
            .Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).ToListAsync();

        var items = rows.Select(r => new AdminReviewDto(r.Id, r.ProductName, r.ProductSlug,
            ReviewsController.DisplayName(r.FullName), r.Phone, r.Rating, r.Comment, r.IsVisible, r.CreatedAt, r.Images));

        return Ok(new { items, totalCount, page, pageSize });
    }

    [HttpPatch("{id:guid}/visible")]
    public async Task<IActionResult> SetVisible(Guid id, [FromQuery] bool isVisible)
    {
        var review = await _db.ProductReviews.FindAsync(id);
        if (review is null) return NotFound();
        review.IsVisible = isVisible;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var review = await _db.ProductReviews.FindAsync(id);
        if (review is null) return NotFound();
        _db.ProductReviews.Remove(review);
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
