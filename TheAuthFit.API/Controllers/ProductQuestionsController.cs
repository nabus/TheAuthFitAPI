using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Product Q&amp;A: a shopper still deciding whether to buy can ask a question on the product
/// page - unlike ProductReview, no purchase is required to ask. Reading is public (so the
/// answer helps every future visitor, not just the asker); asking requires login so answers
/// can't be spammed anonymously. Answering is admin-only - see Admin/AdminProductQuestionsController.
/// </summary>
[ApiController]
public class ProductQuestionsController : ControllerBase
{
    private const int MaxQuestionLength = 500;
    private readonly ApplicationDbContext _db;
    public ProductQuestionsController(ApplicationDbContext db) => _db = db;

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>"Naveen Bangwal" -> "Naveen B." - same convention as ReviewsController.DisplayName,
    /// duplicated rather than shared across controllers to avoid an awkward cross-controller
    /// dependency for one static helper.</summary>
    private static string DisplayName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return "Customer";
        var parts = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 1 ? parts[0] : $"{parts[0]} {char.ToUpperInvariant(parts[^1][0])}.";
    }

    /// <summary>Public: every visible question for this product, newest first - unanswered ones
    /// are included (AnswerText null) so the page can show "Awaiting answer" rather than hiding
    /// that someone already asked, which would just invite a duplicate question.</summary>
    [HttpGet("api/products/{slug}/questions")]
    public async Task<IActionResult> List(string slug, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        var productId = await _db.Products.Where(p => p.Slug == slug).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        if (productId is null) return NotFound();

        pageSize = Math.Clamp(pageSize, 1, 50);
        page = Math.Max(page, 1);

        var rows = await (from q in _db.ProductQuestions
                          join u in _db.Users on q.UserId equals u.Id
                          where q.ProductId == productId && q.IsVisible
                          orderby q.CreatedAt descending
                          select new { q.Id, q.QuestionText, q.AnswerText, q.CreatedAt, q.AnsweredAt, u.FullName })
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        var items = rows.Select(q => new ProductQuestionDto(q.Id, q.QuestionText, q.AnswerText,
            DisplayName(q.FullName), q.CreatedAt, q.AnsweredAt)).ToList();
        return Ok(items);
    }

    /// <summary>Ask a question - any logged-in customer, no purchase required.</summary>
    [HttpPost("api/products/{slug}/questions")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> Ask(string slug, AskQuestionRequest req)
    {
        var text = (req.QuestionText ?? "").Trim();
        if (text.Length == 0) return BadRequest(new { message = "Please enter your question." });
        if (text.Length > MaxQuestionLength)
            return BadRequest(new { message = $"Questions can be at most {MaxQuestionLength} characters." });

        var productId = await _db.Products.Where(p => p.Slug == slug && p.IsActive).Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        if (productId is null) return NotFound();

        var userId = CurrentUserId;
        var question = new ProductQuestion { ProductId = productId.Value, UserId = userId, QuestionText = text };
        _db.ProductQuestions.Add(question);
        await _db.SaveChangesAsync();

        var user = await _db.Users.FindAsync(userId);
        return Ok(new ProductQuestionDto(question.Id, question.QuestionText, null, DisplayName(user?.FullName),
            question.CreatedAt, null));
    }
}
