using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Admin CRUD for blog/lookbook posts. A post is created as DRAFT and only becomes visible on
/// the public site (see BlogController) once Publish is called - PublishedAt is set at that
/// moment, not at creation, so "newest first" on the public list reflects go-live order. Slug is
/// either admin-provided or auto-generated from Title; either way it's slugified and checked for
/// uniqueness (appending -2, -3, ... on a collision) since it's the public URL.
/// </summary>
[ApiController]
[Route("api/admin/blog")]
[Authorize(Policy = "AdminOnly")]
public class AdminBlogController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AdminBlogController(ApplicationDbContext db) { _db = db; }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? category)
    {
        var query = _db.BlogPosts.AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(p => p.Status == status.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(p => p.Category == category.ToUpperInvariant());

        var items = await query.OrderByDescending(p => p.UpdatedAt)
            .Select(p => new AdminBlogPostListItemDto(p.Id, p.Title, p.Slug, p.Category, p.Status, p.CreatedAt, p.UpdatedAt, p.PublishedAt))
            .ToListAsync();
        return Ok(items);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id)
    {
        var p = await _db.BlogPosts.FindAsync(id);
        if (p is null) return NotFound();
        return Ok(ToDetailDto(p));
    }

    [HttpPost]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Create(AdminSaveBlogPostRequest req)
    {
        var (valid, error) = Validate(req);
        if (!valid) return BadRequest(new { message = error });

        var slug = await ResolveUniqueSlug(req.Slug, req.Title, null);
        var post = new BlogPost
        {
            Title = req.Title.Trim(), Slug = slug, Excerpt = req.Excerpt?.Trim(), Body = req.Body,
            CoverImageUrl = req.CoverImageUrl, Category = req.Category.ToUpperInvariant(),
            AuthorName = req.AuthorName?.Trim(), Tags = req.Tags?.Trim()
        };
        _db.BlogPosts.Add(post);
        await _db.SaveChangesAsync();
        return Ok(ToDetailDto(post));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Update(Guid id, AdminSaveBlogPostRequest req)
    {
        var post = await _db.BlogPosts.FindAsync(id);
        if (post is null) return NotFound();

        var (valid, error) = Validate(req);
        if (!valid) return BadRequest(new { message = error });

        var slug = await ResolveUniqueSlug(req.Slug, req.Title, id);
        post.Title = req.Title.Trim();
        post.Slug = slug;
        post.Excerpt = req.Excerpt?.Trim();
        post.Body = req.Body;
        post.CoverImageUrl = req.CoverImageUrl;
        post.Category = req.Category.ToUpperInvariant();
        post.AuthorName = req.AuthorName?.Trim();
        post.Tags = req.Tags?.Trim();
        post.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(ToDetailDto(post));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var post = await _db.BlogPosts.FindAsync(id);
        if (post is null) return NotFound();
        _db.BlogPosts.Remove(post);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPut("{id:guid}/publish")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Publish(Guid id)
    {
        var post = await _db.BlogPosts.FindAsync(id);
        if (post is null) return NotFound();
        post.Status = "PUBLISHED";
        post.PublishedAt = DateTime.UtcNow;
        post.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(ToDetailDto(post));
    }

    [HttpPut("{id:guid}/unpublish")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Unpublish(Guid id)
    {
        var post = await _db.BlogPosts.FindAsync(id);
        if (post is null) return NotFound();
        post.Status = "DRAFT";
        post.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(ToDetailDto(post));
    }

    private static (bool valid, string? error) Validate(AdminSaveBlogPostRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Title)) return (false, "A title is required.");
        if (string.IsNullOrWhiteSpace(req.Body)) return (false, "Post content is required.");
        if (req.Category != "BLOG" && req.Category != "LOOKBOOK") return (false, "Category must be BLOG or LOOKBOOK.");
        return (true, null);
    }

    private static AdminBlogPostDetailDto ToDetailDto(BlogPost p) => new(
        p.Id, p.Title, p.Slug, p.Excerpt, p.Body, p.CoverImageUrl, p.Category, p.Status,
        p.AuthorName, p.Tags, p.CreatedAt, p.UpdatedAt, p.PublishedAt);

    /// <summary>Slugifies the admin-provided slug (or the title, if none was given) and appends
    /// -2, -3, ... on a collision with another post's slug (excluding this post's own id on an
    /// update, so saving a post again without changing its title doesn't collide with itself).</summary>
    private async Task<string> ResolveUniqueSlug(string? requestedSlug, string title, Guid? excludeId)
    {
        var baseSlug = Slugify(string.IsNullOrWhiteSpace(requestedSlug) ? title : requestedSlug);
        if (string.IsNullOrEmpty(baseSlug)) baseSlug = "post";

        var slug = baseSlug;
        var suffix = 1;
        while (await _db.BlogPosts.AnyAsync(p => p.Slug == slug && p.Id != excludeId))
        {
            suffix++;
            slug = $"{baseSlug}-{suffix}";
        }
        return slug;
    }

    private static string Slugify(string input)
    {
        var lowered = input.Trim().ToLowerInvariant();
        var withoutDiacritics = new string(lowered.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray());
        var hyphenated = Regex.Replace(withoutDiacritics, @"[^a-z0-9]+", "-");
        return hyphenated.Trim('-');
    }
}
