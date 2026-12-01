using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Services;

public record ShiprocketShipmentResult(
    string ShiprocketOrderId,
    string ShiprocketShipmentId,
    string? AwbCode,
    string? CourierName,
    string? TrackingUrl);

/// <summary>
/// Talks to Shiprocket's API (https://apiv2.shiprocket.in/v1/external) to turn a paid,
/// packed order into an actual shipment: creates the order on their side, auto-assigns a
/// courier + AWB, and schedules the pickup. Called once, from AdminOrdersController, the
/// moment an order is marked "PACKED". Any failure here is caught by the caller and
/// surfaced to admin rather than blocking the status change - a shopper's order shouldn't
/// get stuck just because Shiprocket's API hiccupped.
/// </summary>
public interface IShiprocketService
{
    Task<ShiprocketShipmentResult> CreateShipmentAsync(Order order, AppUser buyer, UserAddress address);
}

public class ShiprocketService : IShiprocketService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;

    // Shiprocket tokens are valid for ~10 days; cached in-process and refreshed a little
    // early rather than tracked to the exact expiry. A lock keeps concurrent requests from
    // all firing their own login call at once right after the cache goes cold.
    private static string? _cachedToken;
    private static DateTime _cachedTokenExpiresAt = DateTime.MinValue;
    private static readonly SemaphoreSlim TokenLock = new(1, 1);

    public ShiprocketService(IHttpClientFactory httpClientFactory, IConfiguration config)
    {
        _http = httpClientFactory.CreateClient("Shiprocket");
        _config = config;
    }

    private async Task<string> GetTokenAsync()
    {
        if (_cachedToken != null && DateTime.UtcNow < _cachedTokenExpiresAt) return _cachedToken;

        await TokenLock.WaitAsync();
        try
        {
            if (_cachedToken != null && DateTime.UtcNow < _cachedTokenExpiresAt) return _cachedToken;

            var email = _config["Shiprocket:ApiEmail"];
            var password = _config["Shiprocket:ApiPassword"];
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("Shiprocket:ApiEmail / Shiprocket:ApiPassword are missing from appsettings.json.");

            var response = await _http.PostAsJsonAsync("auth/login", new { email, password });
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadFromJsonAsync<ShiprocketLoginResponse>();
            if (body?.Token is null)
                throw new InvalidOperationException("Shiprocket login succeeded but returned no token.");

            _cachedToken = body.Token;
            _cachedTokenExpiresAt = DateTime.UtcNow.AddDays(9); // refresh a day early
            return _cachedToken;
        }
        finally
        {
            TokenLock.Release();
        }
    }

    public async Task<ShiprocketShipmentResult> CreateShipmentAsync(Order order, AppUser buyer, UserAddress address)
    {
        var token = await GetTokenAsync();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var pickupLocation = _config["Shiprocket:PickupLocation"];
        if (string.IsNullOrWhiteSpace(pickupLocation))
            throw new InvalidOperationException("Shiprocket:PickupLocation is missing from appsettings.json.");

        var phoneDigits = new string((buyer.Phone ?? "").Where(char.IsDigit).ToArray());
        if (phoneDigits.Length > 10) phoneDigits = phoneDigits[^10..]; // Shiprocket wants a bare 10-digit number, no country code

        var orderPayload = new
        {
            order_id = order.OrderNumber,
            order_date = order.PlacedAt.ToString("yyyy-MM-dd HH:mm"),
            pickup_location = pickupLocation,
            billing_customer_name = string.IsNullOrWhiteSpace(buyer.FullName) ? "Customer" : buyer.FullName,
            billing_last_name = "",
            billing_address = address.Line1 + (string.IsNullOrWhiteSpace(address.Line2) ? "" : $", {address.Line2}"),
            billing_city = address.City,
            billing_pincode = address.Pincode,
            billing_state = address.State,
            billing_country = address.Country,
            billing_email = string.IsNullOrWhiteSpace(buyer.Email) ? "noemail@theauthfit.com" : buyer.Email,
            billing_phone = phoneDigits,
            shipping_is_billing = true,
            order_items = order.Items.Select(i => new
            {
                name = i.ProductNameSnapshot,
                sku = i.VariantId.ToString("N")[..12], // Shiprocket just needs a stable-per-item identifier
                units = i.Quantity,
                selling_price = i.UnitPrice
            }).ToArray(),
            payment_method = "Prepaid", // every order here is paid via Razorpay before this point
            sub_total = order.Subtotal,
            // No per-product package dimensions are tracked yet, so sensible flat defaults are
            // used for every shipment. Revisit if you start shipping anything unusually large
            // or heavy - Shiprocket uses these for courier rate/selection, not a hard limit.
            length = 30, breadth = 25, height = 8,
            weight = Math.Max(0.3m, 0.25m * order.Items.Sum(i => i.Quantity))
        };

        var createResponse = await _http.PostAsJsonAsync("orders/create/adhoc", orderPayload);
        var createBody = await createResponse.Content.ReadAsStringAsync();
        if (!createResponse.IsSuccessStatusCode)
            throw new InvalidOperationException($"Shiprocket order creation failed ({(int)createResponse.StatusCode}): {createBody}");

        var created = JsonSerializer.Deserialize<ShiprocketCreateOrderResponse>(createBody, JsonOpts)
            ?? throw new InvalidOperationException($"Could not parse Shiprocket's order creation response: {createBody}");
        if (created.ShipmentId is null or 0)
            throw new InvalidOperationException($"Shiprocket didn't return a shipment id: {createBody}");

        string? awbCode = null, courierName = null;
        try
        {
            var awbResponse = await _http.PostAsJsonAsync("courier/assign/awb", new { shipment_id = created.ShipmentId });
            var awbBody = await awbResponse.Content.ReadAsStringAsync();
            if (awbResponse.IsSuccessStatusCode)
            {
                var awb = JsonSerializer.Deserialize<ShiprocketAwbResponse>(awbBody, JsonOpts);
                awbCode = awb?.Response?.Data?.AwbCode;
                courierName = awb?.Response?.Data?.CourierName;
            }
        }
        catch
        {
            // AWB assignment can fail transiently (e.g. no serviceable courier right this
            // moment) without the order creation itself having failed - admin can retry
            // AWB assignment from Shiprocket's own dashboard if this happens.
        }

        if (awbCode != null)
        {
            try
            {
                await _http.PostAsJsonAsync("courier/generate/pickup", new { shipment_id = new[] { created.ShipmentId } });
            }
            catch
            {
                // Same reasoning - pickup scheduling can be retried manually in Shiprocket if needed.
            }
        }

        var trackingUrl = awbCode != null ? $"https://shiprocket.co/tracking/{awbCode}" : null;

        return new ShiprocketShipmentResult(
            created.OrderId.ToString()!, created.ShipmentId.ToString()!, awbCode, courierName, trackingUrl);
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private class ShiprocketLoginResponse
    {
        [JsonPropertyName("token")] public string? Token { get; set; }
    }

    private class ShiprocketCreateOrderResponse
    {
        [JsonPropertyName("order_id")] public long? OrderId { get; set; }
        [JsonPropertyName("shipment_id")] public long? ShipmentId { get; set; }
    }

    private class ShiprocketAwbResponse
    {
        [JsonPropertyName("response")] public ShiprocketAwbResponseInner? Response { get; set; }
    }
    private class ShiprocketAwbResponseInner
    {
        [JsonPropertyName("data")] public ShiprocketAwbData? Data { get; set; }
    }
    private class ShiprocketAwbData
    {
        [JsonPropertyName("awb_code")] public string? AwbCode { get; set; }
        [JsonPropertyName("courier_name")] public string? CourierName { get; set; }
    }
}
