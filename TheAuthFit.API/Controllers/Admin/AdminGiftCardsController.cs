using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Admin view of gift cards / store credit: search purchased cards, issue a card directly as
/// store credit (no payment - e.g. a goodwill credit for a service issue, same idea as a manual
/// loyalty-points adjustment), manually adjust a card's balance, and disable/re-enable a card.
/// Reads compute balance the same way GiftCardsController/OrdersController do - SUM of the
/// card's own ledger rows, never a cached column.
/// </summary>
[ApiController]
[Route("api/admin/giftcards")]
[Authorize(Policy = "AdminOnly")]
public class AdminGiftCardsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AdminGiftCardsController(ApplicationDbContext db) { _db = db; }

    private string CurrentAdminName => User.FindFirstValue(ClaimTypes.Name) ?? "admin";

    /// <summary>Search by code or recipient email/name (partial, case-insensitive). No search
    /// term -&gt; every card, newest first, capped at 200 to keep this endpoint simple (there's
    /// no reason yet to paginate a list this is unlikely to outgrow for a while).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? search)
    {
        var query = _db.GiftCards.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(g => EF.Functions.ILike(g.Code, $"%{term}%")
                || (g.RecipientEmail != null && EF.Functions.ILike(g.RecipientEmail, $"%{term}%"))
                || (g.RecipientName != null && EF.Functions.ILike(g.RecipientName, $"%{term}%")));
        }

        var cards = await query.OrderByDescending(g => g.CreatedAt).Take(200).ToListAsync();
        var cardIds = cards.Select(c => c.Id).ToList();
        var balances = await _db.GiftCardTransactions.Where(t => cardIds.Contains(t.GiftCardId))
            .GroupBy(t => t.GiftCardId).Select(g => new { g.Key, Balance = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Balance);
        var purchaserPhones = await _db.Users
            .Where(u => cards.Select(c => c.PurchasedByUserId).Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.Phone);

        var items = cards.Select(c => new AdminGiftCardListItemDto(
            c.Id, c.Code, c.InitialValue, balances.GetValueOrDefault(c.Id, 0), c.Status,
            c.RecipientEmail, c.RecipientName,
            c.PurchasedByUserId.HasValue ? purchaserPhones.GetValueOrDefault(c.PurchasedByUserId.Value) : null,
            c.ExpiresAt, c.CreatedAt)).ToList();

        return Ok(items);
    }

    [HttpGet("{id:guid}/history")]
    public async Task<IActionResult> History(Guid id)
    {
        var giftCard = await _db.GiftCards.FindAsync(id);
        if (giftCard is null) return NotFound();

        var history = await _db.GiftCardTransactions.Where(t => t.GiftCardId == id)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new { t.Id, t.Type, t.Amount, t.Description, t.CreatedAt, t.OrderId })
            .ToListAsync();
        var orderIds = history.Where(h => h.OrderId.HasValue).Select(h => h.OrderId!.Value).Distinct().ToList();
        var orderNumbers = await _db.Orders.Where(o => orderIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.OrderNumber);

        var dto = history.Select(h => new GiftCardTransactionDto(h.Id, h.Type, h.Amount, h.Description, h.CreatedAt,
            h.OrderId.HasValue ? orderNumbers.GetValueOrDefault(h.OrderId.Value) : null)).ToList();

        return Ok(new { balance = dto.Sum(t => t.Amount), history = dto });
    }

    /// <summary>Issues a brand-new card as pure store credit - ACTIVE immediately, no payment,
    /// no PurchasedByUserId (it wasn't bought by a customer). Typically used for a goodwill
    /// credit or a compensation gesture; Reason is required so it's clear in the ledger why.</summary>
    [HttpPost]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Issue(AdminIssueGiftCardRequest req)
    {
        if (req.Amount <= 0) return BadRequest(new { message = "Amount must be greater than zero." });
        if (string.IsNullOrWhiteSpace(req.RecipientEmail)) return BadRequest(new { message = "A recipient email is required." });
        if (string.IsNullOrWhiteSpace(req.Reason)) return BadRequest(new { message = "A reason is required." });

        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        string code;
        var attempt = 0;
        do
        {
            if (++attempt > 20) return StatusCode(500, new { message = "Could not generate a unique gift card code. Please try again." });
            var chars = new char[8];
            for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[Random.Shared.Next(alphabet.Length)];
            code = $"TFA-{new string(chars, 0, 4)}-{new string(chars, 4, 4)}";
        } while (await _db.GiftCards.AnyAsync(g => g.Code == code));

        var giftCard = new GiftCard
        {
            Code = code, InitialValue = req.Amount, Status = "ACTIVE",
            RecipientEmail = req.RecipientEmail.Trim(), RecipientName = req.RecipientName?.Trim(),
            ExpiresAt = req.ExpiresAt
        };
        _db.GiftCards.Add(giftCard);
        _db.GiftCardTransactions.Add(new GiftCardTransaction
        {
            GiftCardId = giftCard.Id, Type = "ISSUED", Amount = req.Amount,
            Description = $"{req.Reason.Trim()} ({CurrentAdminName})"
        });
        await _db.SaveChangesAsync();

        return Ok(new AdminGiftCardListItemDto(giftCard.Id, giftCard.Code, giftCard.InitialValue, req.Amount,
            giftCard.Status, giftCard.RecipientEmail, giftCard.RecipientName, null, giftCard.ExpiresAt, giftCard.CreatedAt));
    }

    /// <summary>Manual balance correction - Amount can be either sign. Blocks the balance from
    /// going negative, same guard as AdminUsersController.AdjustLoyalty.</summary>
    [HttpPost("{id:guid}/adjust")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Adjust(Guid id, AdminGiftCardAdjustRequest req)
    {
        var giftCard = await _db.GiftCards.FindAsync(id);
        if (giftCard is null) return NotFound();
        if (req.Amount == 0) return BadRequest(new { message = "Enter a non-zero amount." });
        if (string.IsNullOrWhiteSpace(req.Reason)) return BadRequest(new { message = "A reason is required." });

        var balance = await _db.GiftCardTransactions.Where(t => t.GiftCardId == id).SumAsync(t => (decimal?)t.Amount) ?? 0;
        if (balance + req.Amount < 0) return BadRequest(new { message = $"This would take the balance below zero (current balance: Rs. {balance:0.00})." });

        _db.GiftCardTransactions.Add(new GiftCardTransaction
        {
            GiftCardId = id, Type = "ADJUSTED", Amount = req.Amount,
            Description = $"{req.Reason.Trim()} ({CurrentAdminName})"
        });
        await _db.SaveChangesAsync();

        return Ok(new { newBalance = balance + req.Amount });
    }

    [HttpPut("{id:guid}/status")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> SetStatus(Guid id, AdminSetGiftCardStatusRequest req)
    {
        if (req.Status != "ACTIVE" && req.Status != "DISABLED")
            return BadRequest(new { message = "Status must be ACTIVE or DISABLED." });

        var giftCard = await _db.GiftCards.FindAsync(id);
        if (giftCard is null) return NotFound();
        if (giftCard.Status == "PENDING_PAYMENT")
            return BadRequest(new { message = "This card hasn't been paid for yet." });

        giftCard.Status = req.Status;
        await _db.SaveChangesAsync();
        return Ok(new { giftCard.Status });
    }
}
