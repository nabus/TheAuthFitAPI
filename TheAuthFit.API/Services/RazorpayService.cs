using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TheAuthFit.API.Services;

public interface IPaymentService
{
    Task<(string razorpayOrderId, string keyId)> CreateOrderAsync(decimal amountInRupees, string receiptId);
    bool VerifySignature(string razorpayOrderId, string razorpayPaymentId, string razorpaySignature);
    bool VerifyWebhookSignature(string payloadJson, string signatureHeader);
    Task<string> RefundPaymentAsync(string razorpayPaymentId, decimal amountInRupees, string notes);
}

/// <summary>
/// Thin wrapper around Razorpay's Orders API. Razorpay is recommended for India because it
/// natively supports UPI (incl. UPI intent/collect and QR), cards, netbanking, and wallets
/// in one checkout widget, and settles in INR without extra FX steps. Cashfree Payments is a
/// solid alternative with comparable UPI coverage and sometimes lower blended fees - swap
/// this class for a CashfreeService implementing IPaymentService if you prefer it; nothing
/// else in the codebase needs to change.
/// </summary>
public class RazorpayService : IPaymentService
{
    private readonly IConfiguration _config;
    private readonly HttpClient _http;

    public RazorpayService(IConfiguration config, IHttpClientFactory httpFactory)
    {
        _config = config;
        _http = httpFactory.CreateClient();

        var keyId = _config["Razorpay:KeyId"];
        var keySecret = _config["Razorpay:KeySecret"];
        var authBytes = Encoding.ASCII.GetBytes($"{keyId}:{keySecret}");
        _http.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(authBytes));
    }

    public async Task<(string, string)> CreateOrderAsync(decimal amountInRupees, string receiptId)
    {
        var payload = new
        {
            amount = (int)(amountInRupees * 100), // Razorpay expects paise
            currency = "INR",
            receipt = receiptId,
            payment_capture = 1
        };

        var req = new HttpRequestMessage(HttpMethod.Post, "https://api.razorpay.com/v1/orders")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        var resp = await _http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = json.GetProperty("id").GetString()!;

        return (orderId, _config["Razorpay:KeyId"]!);
    }

    /// <summary>
    /// Called after the client-side Razorpay checkout succeeds. Verifies
    /// HMAC-SHA256(order_id + "|" + payment_id, key_secret) == signature.
    /// </summary>
    public bool VerifySignature(string razorpayOrderId, string razorpayPaymentId, string razorpaySignature)
    {
        var secret = _config["Razorpay:KeySecret"]!;
        var payload = $"{razorpayOrderId}|{razorpayPaymentId}";
        var expected = ComputeHmac(payload, secret);
        return SlowEquals(expected, razorpaySignature);
    }

    /// <summary>
    /// Issues a real (partial or full) refund against an already-captured payment, via
    /// Razorpay's /v1/payments/{id}/refund. Used for per-item return refunds - amountInRupees
    /// is deliberately the single item's price, not the whole order, so refunding one
    /// returned item out of a multi-item order leaves the rest of the payment untouched.
    /// With Razorpay:KeyId set to a rzp_test_* key (as configured in appsettings.json right
    /// now), this hits Razorpay's test environment - no real money moves, same as the
    /// checkout flow itself.
    /// </summary>
    public async Task<string> RefundPaymentAsync(string razorpayPaymentId, decimal amountInRupees, string notes)
    {
        var payload = new
        {
            amount = (int)Math.Round(amountInRupees * 100), // paise
            notes = new { reason = notes }
        };

        var req = new HttpRequestMessage(HttpMethod.Post, $"https://api.razorpay.com/v1/payments/{razorpayPaymentId}/refund")
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        var resp = await _http.SendAsync(req);
        var body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Razorpay refund failed ({(int)resp.StatusCode}): {body}");

        var json = JsonSerializer.Deserialize<JsonElement>(body);
        return json.GetProperty("id").GetString()
            ?? throw new InvalidOperationException($"Razorpay refund succeeded but returned no refund id: {body}");
    }

    /// <summary>Verifies the X-Razorpay-Signature header on incoming webhook calls.</summary>
    public bool VerifyWebhookSignature(string payloadJson, string signatureHeader)
    {
        var secret = _config["Razorpay:WebhookSecret"]!;
        var expected = ComputeHmac(payloadJson, secret);
        return SlowEquals(expected, signatureHeader);
    }

    private static string ComputeHmac(string payload, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static bool SlowEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}
