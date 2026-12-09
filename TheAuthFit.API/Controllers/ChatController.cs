using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// AI-powered storefront support chat widget. Open to guests (product/policy questions only) and,
/// when a valid customer JWT is attached, also answers "where's my order"-type questions using
/// that shopper's own data. Auth is resolved manually here (NOT via [Authorize]) specifically so
/// an anonymous visitor is never rejected outright - see ClaudeChatService for how the two tool
/// sets differ, and why that's safe (every order lookup is scoped to this resolved user id
/// server-side, never trusted from anything the model sends).
/// </summary>
[ApiController]
[Route("api/chat")]
public class ChatController : ControllerBase
{
    private readonly IClaudeChatService _chat;
    public ChatController(IClaudeChatService chat) => _chat = chat;

    // Keeps a long-running conversation's cost/latency bounded - older turns are simply dropped
    // rather than summarized, since a support chat rarely needs more context than this.
    private const int MaxHistoryTurns = 20;
    private const int MaxMessageLength = 2000;

    [HttpPost]
    public async Task<IActionResult> Send(ChatRequestDto req, CancellationToken ct)
    {
        if (req.Messages is null || req.Messages.Count == 0) return BadRequest("No message provided.");
        if (req.Messages.Any(m => string.IsNullOrWhiteSpace(m.Content))) return BadRequest("Empty message.");
        if (req.Messages.Any(m => m.Content.Length > MaxMessageLength))
            return BadRequest($"A message is too long (max {MaxMessageLength} characters).");

        var history = req.Messages.TakeLast(MaxHistoryTurns)
            .Select(m => new ChatTurn(m.Role == "assistant" ? "assistant" : "user", m.Content))
            .ToList();

        // Optional auth: try to resolve a customer identity from the Authorization header if one
        // was sent, but never reject the request for not having one - a guest just gets the
        // narrower, no-login-required tool set (see ClaudeChatService.BuildTools).
        Guid? currentUserId = null;
        var authResult = await HttpContext.AuthenticateAsync("Customer");
        if (authResult.Succeeded && Guid.TryParse(authResult.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var uid))
            currentUserId = uid;

        try
        {
            var reply = await _chat.GetReplyAsync(history, currentUserId, ct);
            return Ok(new ChatResponseDto(reply));
        }
        catch (Exception ex)
        {
            return StatusCode(502, new ChatResponseDto($"Sorry, the chat assistant is temporarily unavailable. ({ex.Message})"));
        }
    }
}
