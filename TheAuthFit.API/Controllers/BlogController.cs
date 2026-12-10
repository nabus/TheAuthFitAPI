using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Public read-only blog/lookbook listing - only ever returns Status=PUBLISHED posts (a draft is
/// invisible here even if you know its slug), same "no [Authorize], open to any visitor" pattern
/// as ContactController/NewsletterController.
/// </summary>
[ApiController]
[Route("api/blog")]
public class BlogController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public BlogController(ApplicationDbContext db) { _db = db; }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? category, [FromQuery] int page = 1, [FromQuery] int pageSize = 12)
    {
        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 50) pageSize = 12;

        var query = _db.BlogPosts.Where(p => p.Status == "PUBLISHED");
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(p => p.Category == category.ToUpperInvariant());

        var totalCount = await query.CountAsync();
        var items = await query.OrderByDescending(p => p.PublishedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new BlogPostListItemDto(p.Id, p.Title, p.Slug, p.Excerpt, p.CoverImageUrl, p.Category, p.AuthorName, p.PublishedAt))
            .ToListAsync();

        return Ok(new { items, totalCount, page, pageSize });
    }

    [HttpGet("{slug}")]
    public async Task<IActionResult> Detail(string slug)
    {
        var p = await _db.BlogPosts.FirstOrDefaultAsync(x => x.Slug == slug && x.Status == "PUBLISHED");
        if (p is null) return NotFound();

        return Ok(new BlogPostDetailDto(p.Id, p.Title, p.Slug, p.Excerpt, p.Body, p.CoverImageUrl, p.Category, p.AuthorName, p.Tags, p.PublishedAt));
    }
}
