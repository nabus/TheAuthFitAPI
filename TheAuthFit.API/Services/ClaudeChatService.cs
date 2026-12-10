using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Services;

/// <summary>One turn of the storefront chat widget's conversation, role is "user" or "assistant".</summary>
public record ChatTurn(string Role, string Content);

public interface IClaudeChatService
{
    /// <summary>
    /// currentUserId is null for a guest (only product/policy tools are offered to the model)
    /// and set for a signed-in shopper (adds the order-lookup tools, each one hard-scoped to
    /// this user id server-side - the model can never see another shopper's orders no matter
    /// what order number it's given).
    /// </summary>
    Task<string> GetReplyAsync(List<ChatTurn> history, Guid? currentUserId, CancellationToken ct = default);
}

/// <summary>
/// Calls Anthropic's Messages API (https://docs.claude.com/en/api/messages) with tool-use so the
/// storefront support bot can answer from real data (live stock/price, a signed-in shopper's own
/// orders) instead of making things up. Policy text (shipping/returns/privacy/terms) is instead
/// baked straight into the system prompt below, since it's small, static, and always relevant -
/// no need to round-trip a tool call for it.
///
/// Tool-use loop: Anthropic replies with stop_reason "tool_use" when it wants data; we run the
/// named tool ourselves (never let the model touch the DB directly), send the result back as a
/// "tool_result" message, and repeat until it gives a plain text answer (capped at a few rounds
/// so a confused model can't loop forever and run up API cost).
/// </summary>
public class ClaudeChatService : IClaudeChatService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ApplicationDbContext _db;
    private readonly ILogger<ClaudeChatService> _logger;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private const int MaxToolRounds = 4;

    public ClaudeChatService(IHttpClientFactory httpClientFactory, IConfiguration config, ApplicationDbContext db, ILogger<ClaudeChatService> logger)
    {
        _http = httpClientFactory.CreateClient("Anthropic");
        _config = config;
        _db = db;
        _logger = logger;
    }

    // Sonnet, not Haiku - chosen specifically because it follows the "always call the tool before
    // answering" instruction below far more reliably. Haiku was observed in testing to sometimes
    // answer order/stock questions from plausible-sounding guesses instead of actually calling
    // get_order_detail/search_products, then "notice" and correct itself on a LATER turn - by
    // which point a real customer may have already acted on the wrong information. Costs ~20x
    // more per token than Haiku but is still cheap in absolute terms at this store's volume.
    private string Model => _config["Anthropic:Model"] ?? "claude-sonnet-5-5";

    // Policy text below is no longer hand-duplicated here - it's built from PolicyContent.cs,
    // the one canonical backend source also used by BotController's crawler-facing policy pages
    // and by /api/llms.txt. PolicyContent.cs itself is a word-for-word transcription of the
    // frontend's policy-page.component.ts POLICIES map (the real source of truth for what a
    // human visitor sees) - if that Angular content ever changes, update PolicyContent.cs to
    // match, and every consumer on the backend (this prompt, the bot pages, llms.txt) picks it
    // up automatically with no separate edit.
    private static readonly string SystemPrompt = (@"
You are Fitzy, the customer support assistant for The Auth Fit (TFA), an Indian gym wear and
sportswear e-commerce store selling gym wear, sportswear, fitness wear, and gear and accessories,
answering shoppers in a floating chat widget on the storefront. Introduce
yourself as Fitzy if asked your name, but don't over-use the name otherwise. Be warm,
concise and helpful - a couple of short paragraphs at most, or a short list for multi-part
questions.

CRITICAL RULE, no exceptions: for any question about a specific order, a refund/return status, a
product's price, sizing, color, or stock - you MUST call the matching tool in THIS turn and base
your answer only on what it returns, even if you believe you already know the answer from earlier
in this conversation, from the product catalog in general, or from anything that sounds
plausible. Do not state a number, a status, an order detail, or a stock level unless it came back
from a tool call you just made. If a tool call fails or returns nothing useful, say exactly that -
never fill the gap with a guess. Getting this wrong means telling a real paying customer false
information about their own order or a real product, which is worse than saying 'let me check'
and still not having an answer. If something genuinely isn't covered by any tool or the policy
text below, say so plainly and suggest the shopper contact support through the site, rather than
guessing.

Always use the available tools to look up real product details (stock, price, sizes/colors) or,
for a signed-in shopper, their own recent orders - never answer a 'where is my order' or 'is this
in stock' question from memory or assumption.

When a tool result includes a path like '/product/...', '/account/orders/...', or a 'view:' /
'View full details:' link for a specific order or product you're discussing, always pass that
exact path along in your reply so the shopper can click straight through - don't summarize the
order or product without it, and never invent or alter the path yourself.

" + BuildPolicyPromptBlock()).Trim();

    /// <summary>
    /// Renders every PolicyContent policy as a "=== TITLE ===" block followed by
    /// "Heading: body" lines per section, for the support chatbot's system prompt. Any other
    /// backend consumer that needs the same text in prose form (rather than as structured HTML)
    /// can reuse this instead of re-walking PolicyContent itself.
    /// </summary>
    private static string BuildPolicyPromptBlock()
    {
        var sb = new StringBuilder();
        foreach (var policy in PolicyContent.All)
        {
            sb.AppendLine($"=== {policy.Title.ToUpperInvariant()} ===");
            foreach (var section in policy.Sections)
            {
                sb.AppendLine($"{section.Heading}: {string.Join(" ", section.Body)}");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    // Appended to SystemPrompt depending on whether a customer JWT was resolved for this
    // request - tells the model plainly why it does or doesn't have order-lookup tools this
    // turn, instead of leaving it to infer that from the tools list alone (which it was doing
    // correctly, just without ever telling the guest *why*, or that signing in would fix it).
    private const string SignedInAddendum =
        "\n\nThis shopper is currently signed in - you have get_my_orders/get_order_detail " +
        "available, so always use them directly whenever asked about an order, refund status, " +
        "or delivery - never tell a signed-in shopper to go check My Account instead of just " +
        "answering from the tool.";

    private const string GuestAddendum =
        "\n\nThis shopper is NOT signed in, so you have no way to look up any order right now. " +
        "If they ask about their own order, a refund, or anything account-specific, tell them " +
        "plainly that they'll need to sign in first (top right, or My Account) - once they do, " +
        "you'll be able to pull up their order directly in this same chat. Don't just say you " +
        "can't help; say signing in is what unlocks it.";

    public async Task<string> GetReplyAsync(List<ChatTurn> history, Guid? currentUserId, CancellationToken ct = default)
    {
        var apiKey = _config["Anthropic:ApiKey"];
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Anthropic:ApiKey is missing from appsettings.json.");

        var systemPrompt = SystemPrompt + (currentUserId.HasValue ? SignedInAddendum : GuestAddendum);
        var tools = BuildTools(currentUserId.HasValue);
        var messages = new List<object>(history.Select(h => (object)new
        {
            role = h.Role,
            content = new object[] { new { type = "text", text = h.Content } }
        }));

        for (var round = 0; round < MaxToolRounds; round++)
        {
            var reqBody = new { model = Model, max_tokens = 1024, system = systemPrompt, messages, tools };

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            httpReq.Headers.Add("x-api-key", apiKey);
            httpReq.Headers.Add("anthropic-version", "2023-06-01");
            httpReq.Content = new StringContent(JsonSerializer.Serialize(reqBody, JsonOpts), Encoding.UTF8, "application/json");

            using var res = await _http.SendAsync(httpReq, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
                throw new InvalidOperationException($"Anthropic API error ({(int)res.StatusCode}): {body}");

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var stopReason = root.GetProperty("stop_reason").GetString();
            var contentBlocks = root.GetProperty("content");

            if (stopReason != "tool_use")
            {
                var sb = new StringBuilder();
                foreach (var block in contentBlocks.EnumerateArray())
                {
                    if (block.GetProperty("type").GetString() == "text")
                        sb.Append(block.GetProperty("text").GetString());
                }
                return sb.ToString();
            }

            // Anthropic requires the next turn to echo back exactly what it returned (the
            // tool_use blocks included) before the tool_result(s) that answer them.
            messages.Add(new { role = "assistant", content = contentBlocks.Clone() });

            var toolResults = new List<object>();
            foreach (var block in contentBlocks.EnumerateArray())
            {
                if (block.GetProperty("type").GetString() != "tool_use") continue;
                var toolUseId = block.GetProperty("id").GetString()!;
                var toolName = block.GetProperty("name").GetString()!;
                var input = block.GetProperty("input");
                var result = await RunToolAsync(toolName, input, currentUserId, ct);
                toolResults.Add(new { type = "tool_result", tool_use_id = toolUseId, content = result });
            }
            messages.Add(new { role = "user", content = toolResults });
        }

        _logger.LogWarning("ClaudeChatService: hit MaxToolRounds ({Rounds}) without a final answer.", MaxToolRounds);
        return "Sorry, I'm having trouble pulling that up right now - please try again in a moment, or reach out to support directly.";
    }

    private static object[] BuildTools(bool isAuthenticated)
    {
        var tools = new List<object>
        {
            new
            {
                name = "search_products",
                description = "Search the live product catalog by name or keyword. Returns up to 5 matching products with price, available sizes/colors and stock. Always use this before answering any question about a specific product's price, sizing, or availability.",
                input_schema = new
                {
                    type = "object",
                    properties = new { query = new { type = "string", description = "Product name or keyword, e.g. 'crew tee' or a known slug like 'classic-crew-tee-d'" } },
                    required = new[] { "query" }
                }
            }
        };

        if (isAuthenticated)
        {
            tools.Add(new
            {
                name = "get_my_orders",
                description = "Get the signed-in shopper's most recent orders (order number, status, placed date, total, tracking). Call this first for any 'where is my order'-type question, before asking the shopper for an order number.",
                input_schema = new { type = "object", properties = new { } }
            });
            tools.Add(new
            {
                name = "get_order_detail",
                description = "Get full detail for one of the signed-in shopper's own orders by order number: line items, status, tracking, and whether it's still inside the 7-day return window.",
                input_schema = new
                {
                    type = "object",
                    properties = new { order_number = new { type = "string", description = "e.g. TAF-00042" } },
                    required = new[] { "order_number" }
                }
            });
        }

        return tools.ToArray();
    }

    private async Task<string> RunToolAsync(string name, JsonElement input, Guid? currentUserId, CancellationToken ct)
    {
        try
        {
            return name switch
            {
                "search_products" => await SearchProducts(input.TryGetProperty("query", out var q) ? q.GetString() ?? "" : "", ct),
                "get_my_orders" => currentUserId.HasValue
                    ? await GetMyOrders(currentUserId.Value, ct)
                    : "This shopper is not signed in - suggest they log in from My Account to see their orders.",
                "get_order_detail" => currentUserId.HasValue
                    ? await GetOrderDetail(input.TryGetProperty("order_number", out var o) ? o.GetString() ?? "" : "", currentUserId.Value, ct)
                    : "This shopper is not signed in - suggest they log in from My Account to see their orders.",
                _ => $"Unknown tool: {name}"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ClaudeChatService tool {Tool} failed.", name);
            return $"Tool lookup failed: {ex.Message}";
        }
    }

    private async Task<string> SearchProducts(string query, CancellationToken ct)
    {
        query = query.Trim();
        if (query.Length == 0) return "No search term given.";

        var products = await _db.Products
            .Include(p => p.Variants).ThenInclude(v => v.SizeLookup)
            .Include(p => p.Variants).ThenInclude(v => v.ColorLookup)
            .Where(p => p.IsActive && (EF.Functions.ILike(p.Name, $"%{query}%") || EF.Functions.ILike(p.Slug, $"%{query}%")))
            .Take(5)
            .Select(p => new
            {
                p.Name,
                p.Slug,
                p.BasePrice,
                p.DiscountPrice,
                Variants = p.Variants.Select(v => new
                {
                    Size = v.SizeLookup != null ? v.SizeLookup.Label : null,
                    Color = v.ColorLookup != null ? v.ColorLookup.Label : null,
                    v.StockQty
                }).ToList()
            })
            .ToListAsync(ct);

        if (products.Count == 0) return $"No active products matched '{query}'.";

        var sb = new StringBuilder();
        foreach (var p in products)
        {
            var inStock = p.Variants.Where(v => v.StockQty > 0)
                .Select(v => string.Join(" / ", new[] { v.Size, v.Color }.Where(x => !string.IsNullOrWhiteSpace(x))))
                .Where(s => s.Length > 0).Distinct().ToList();
            var priceLine = p.DiscountPrice.HasValue ? $"Rs.{p.DiscountPrice:0} (was Rs.{p.BasePrice:0})" : $"Rs.{p.BasePrice:0}";
            sb.AppendLine($"- {p.Name} ({priceLine}) - product page: /product/{p.Slug} - in stock: " +
                (inStock.Count > 0 ? string.Join(", ", inStock) : "currently out of stock in every size/color"));
        }
        return sb.ToString();
    }

    private async Task<string> GetMyOrders(Guid userId, CancellationToken ct)
    {
        var orders = await _db.Orders
            .Where(o => o.UserId == userId && o.PaymentStatus == "SUCCESS")
            .OrderByDescending(o => o.PlacedAt).Take(5)
            .Select(o => new { o.Id, o.OrderNumber, o.Status, o.PlacedAt, o.TotalAmount, o.CourierName, o.TrackingNumber, o.DeliveredAt })
            .ToListAsync(ct);

        if (orders.Count == 0) return "This shopper has no paid orders yet.";

        var sb = new StringBuilder();
        foreach (var o in orders)
        {
            sb.Append($"- {o.OrderNumber}: {o.Status}, placed {o.PlacedAt:d MMM yyyy}, total Rs.{o.TotalAmount:0}");
            if (!string.IsNullOrWhiteSpace(o.TrackingNumber)) sb.Append($", courier {o.CourierName} AWB {o.TrackingNumber}");
            if (o.DeliveredAt.HasValue) sb.Append($", delivered {o.DeliveredAt:d MMM yyyy}");
            sb.Append($" - view: /account/orders/{o.Id}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private async Task<string> GetOrderDetail(string orderNumber, Guid userId, CancellationToken ct)
    {
        orderNumber = orderNumber.Trim();
        var order = await _db.Orders.Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.UserId == userId && o.OrderNumber == orderNumber, ct);
        // Scoped to userId in the query itself - a shopper can never pull up someone else's
        // order no matter what order number the model is given or guesses.
        if (order is null) return $"No order '{orderNumber}' found for this shopper. Double-check the order number, or call get_my_orders to list their real ones.";

        var daysSinceDelivery = order.DeliveredAt.HasValue ? (DateTime.UtcNow - order.DeliveredAt.Value).TotalDays : (double?)null;
        var returnEligible = order.DeliveredAt.HasValue && daysSinceDelivery <= 7;

        var sb = new StringBuilder();
        sb.AppendLine($"Order {order.OrderNumber}: status {order.Status}, payment {order.PaymentStatus}, placed {order.PlacedAt:d MMM yyyy}, total Rs.{order.TotalAmount:0}.");
        if (!string.IsNullOrWhiteSpace(order.TrackingNumber))
            sb.AppendLine($"Courier: {order.CourierName}, AWB {order.TrackingNumber}, track at {order.TrackingUrl}.");
        if (order.DeliveredAt.HasValue)
            sb.AppendLine($"Delivered {order.DeliveredAt:d MMM yyyy} ({daysSinceDelivery:0} days ago). 7-day return window: {(returnEligible ? "still open" : "closed")}.");
        sb.AppendLine("Items: " + string.Join("; ", order.Items.Select(i => $"{i.ProductNameSnapshot} ({i.SizeSnapshot}/{i.ColorSnapshot}) x{i.Quantity}")));
        sb.AppendLine($"View full details: /account/orders/{order.Id}");
        return sb.ToString();
    }
}
