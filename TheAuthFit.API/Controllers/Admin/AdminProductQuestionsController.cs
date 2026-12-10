using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>Answer customer questions, hide/show one (hidden ones drop out of the public
/// product-page list), or delete it permanently. Mirrors AdminReviewsController's shape.</summary>
[ApiController]
[Route("api/admin/product-questions")]
[Authorize(Policy = "AdminOnly")]
public class AdminProductQuestionsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public AdminProductQuestionsController(ApplicationDbContext db) => _db = db;

    private Guid CurrentAdminId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool? answered, [FromQuery] bool? isVisible,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = from q in _db.ProductQuestions
                    join p in _db.Products on q.ProductId equals p.Id
                    join u in _db.Users on q.UserId equals u.Id
                    select new
                    {
                        q.Id, ProductName = p.Name, ProductSlug = p.Slug, u.FullName, u.Phone,
                        q.QuestionText, q.AnswerText, q.IsVisible, q.CreatedAt, q.AnsweredAt
                    };

        if (answered.HasValue) query = answered.Value
            ? query.Where(q => q.AnswerText != null)
            : query.Where(q => q.AnswerText == null);
        if (isVisible.HasValue) query = query.Where(q => q.IsVisible == isVisible.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(q => q.ProductName.ToLower().Contains(term)
                || (q.FullName != null && q.FullName.ToLower().Contains(term))
                || q.Phone.ToLower().Contains(term)
                || q.QuestionText.ToLower().Contains(term));
        }

        var totalCount = await query.CountAsync();
        // Unanswered-first, then newest - so the admin's inbox naturally surfaces what still
        // needs a reply instead of burying it under already-answered history.
        var rows = await query
            .OrderBy(q => q.AnswerText != null).ThenByDescending(q => q.CreatedAt)
            .Skip((Math.Max(page, 1) - 1) * pageSize).Take(pageSize).ToListAsync();

        var items = rows.Select(q => new AdminProductQuestionDto(q.Id, q.ProductName, q.ProductSlug,
            q.FullName ?? "Customer", q.Phone, q.QuestionText, q.AnswerText, q.IsVisible, q.CreatedAt, q.AnsweredAt));

        return Ok(new { items, totalCount, page, pageSize });
    }

    [HttpPut("{id:guid}/answer")]
    public async Task<IActionResult> Answer(Guid id, AnswerQuestionRequest req)
    {
        var text = (req.AnswerText ?? "").Trim();
        if (text.Length == 0) return BadRequest(new { message = "Please enter an answer." });
        if (text.Length > 2000) return BadRequest(new { message = "Answers can be at most 2000 characters." });

        var question = await _db.ProductQuestions.FindAsync(id);
        if (question is null) return NotFound();

        question.AnswerText = text;
        question.AnsweredAt = DateTime.UtcNow;
        question.AnsweredByUserId = CurrentAdminId;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPatch("{id:guid}/visible")]
    public async Task<IActionResult> SetVisible(Guid id, [FromQuery] bool isVisible)
    {
        var question = await _db.ProductQuestions.FindAsync(id);
        if (question is null) return NotFound();
        question.IsVisible = isVisible;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var question = await _db.ProductQuestions.FindAsync(id);
        if (question is null) return NotFound();
        _db.ProductQuestions.Remove(question);
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
