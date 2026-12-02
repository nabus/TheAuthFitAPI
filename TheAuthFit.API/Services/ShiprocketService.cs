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

public record ShiprocketReturnPickupResult(
    string ShiprocketOrderId,
    string? AwbCode,
    string? CourierName);

/// <summary>Result of a delivery-pincode check for the storefront's "Check delivery" box.
/// EstimatedDelivery is Shiprocket's own ETD string (whatever format their API returns, e.g.
/// an ISO date or a day count) from the fastest available courier, passed through as-is rather
/// than parsed - it's just displayed to the shopper, never computed with.</summary>
public record PincodeServiceabilityResult(
    bool Serviceable,
    string? EstimatedDelivery,
    bool CodAvailable);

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
    /// <summary>Cancels an already-created Shiprocket shipment (order marked PACKED, not yet
    /// picked up) - called when a customer or admin cancels the order on our side, so the
    /// courier pickup doesn't still go ahead. Takes Shiprocket's own order id (Order.ShiprocketOrderId),
    /// not our OrderNumber.</summary>
    Task CancelShipmentAsync(string shiprocketOrderId);

    /// <summary>
    /// Creates a reverse-pickup shipment on Shiprocket: a courier is sent to collect the item
    /// FROM the shopper's own delivery address and bring it back TO the store's return
    /// warehouse (the opposite direction of CreateShipmentAsync). Called once, from
    /// AdminReturnsController, the moment a return is marked "APPROVED".
    /// </summary>
    Task<ShiprocketReturnPickupResult> CreateReturnPickupAsync(ReturnRequest returnRequest, Order order, AppUser buyer, UserAddress pickupAddress);

    /// <summary>
    /// Checks whether Shiprocket has a courier that delivers from the store's pickup location
    /// to the given 6-digit pincode - the "Check delivery" box on the product detail page.
    /// Read-only; doesn't create or touch any order.
    /// </summary>
    Task<PincodeServiceabilityResult> CheckServiceabilityAsync(string deliveryPincode);
}

public class ShiprocketService : IShiprocketService
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly ILogger<ShiprocketService> _logger;

    // Shiprocket tokens are valid for ~10 days; cached in-process and refreshed a little
    // early rather than tracked to the exact expiry. A lock keeps concurrent requests from
    // all firing their own login call at once right after the cache goes cold.
    private static string? _cachedToken;
    private static DateTime _cachedTokenExpiresAt = DateTime.MinValue;
    private static readonly SemaphoreSlim TokenLock = new(1, 1);

    public ShiprocketService(IHttpClientFactory httpClientFactory, IConfiguration config, ILogger<ShiprocketService> logger)
    {
        _logger = logger;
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
        // Shiprocket:TestMode short-circuits before any network call - no login, no order
        // creation, no AWB/pickup. Lets admin click through every order status (Packed,
        // Shipped, Delivered, ...) and verify the whole flow without touching the live
        // Shiprocket account. Fake ids are clearly marked so they're never mistaken for a
        // real shipment if they ever show up in a screenshot or support ticket.
        if (_config.GetValue<bool>("Shiprocket:TestMode"))
        {
            _logger.LogWarning("[SHIPROCKET TEST MODE] Skipping real API call for order {OrderNumber}", order.OrderNumber);
            var fakeId = $"TEST-{order.OrderNumber}";
            return new ShiprocketShipmentResult(fakeId, fakeId, "TEST-AWB-0000", "Test Courier", null);
        }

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

    public async Task CancelShipmentAsync(string shiprocketOrderId)
    {
        if (_config.GetValue<bool>("Shiprocket:TestMode"))
        {
            _logger.LogWarning("[SHIPROCKET TEST MODE] Skipping real cancel call for Shiprocket order {ShiprocketOrderId}", shiprocketOrderId);
            return;
        }

        var token = await GetTokenAsync();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (!long.TryParse(shiprocketOrderId, out var orderIdNum))
            throw new InvalidOperationException($"Shiprocket order id '{shiprocketOrderId}' isn't numeric - can't cancel.");

        var response = await _http.PostAsJsonAsync("orders/cancel", new { ids = new[] { orderIdNum } });
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Shiprocket cancel failed ({(int)response.StatusCode}): {body}");
    }

    public async Task<ShiprocketReturnPickupResult> CreateReturnPickupAsync(ReturnRequest returnRequest, Order order, AppUser buyer, UserAddress pickupAddress)
    {
        if (_config.GetValue<bool>("Shiprocket:TestMode"))
        {
            _logger.LogWarning("[SHIPROCKET TEST MODE] Skipping real return-pickup API call for return {ReturnId} / order {OrderNumber}", returnRequest.Id, order.OrderNumber);
            var fakeId = $"TEST-RETURN-{order.OrderNumber}";
            return new ShiprocketReturnPickupResult(fakeId, "TEST-RETURN-AWB-0000", "Test Courier");
        }

        var token = await GetTokenAsync();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // The warehouse this item is coming back TO - looked up live from Shiprocket's own
        // pickup-locations API by the same Shiprocket:PickupLocation name already used for
        // forward orders (your "work" address, as already set up in the Shiprocket dashboard),
        // rather than asking for it to be entered a second time here. The return-order endpoint
        // needs the full address spelled out, not just the location name, which is what this
        // lookup resolves.
        var pickupLocationName = _config["Shiprocket:PickupLocation"];
        if (string.IsNullOrWhiteSpace(pickupLocationName))
            throw new InvalidOperationException("Shiprocket:PickupLocation is missing from appsettings.json.");

        var warehouse = await GetPickupLocationAddressAsync(pickupLocationName);

        var customerPhoneDigits = new string((buyer.Phone ?? "").Where(char.IsDigit).ToArray());
        if (customerPhoneDigits.Length > 10) customerPhoneDigits = customerPhoneDigits[^10..];
        var warehousePhoneDigits = new string((warehouse.Phone ?? "").Where(char.IsDigit).ToArray());
        if (warehousePhoneDigits.Length > 10) warehousePhoneDigits = warehousePhoneDigits[^10..];

        var item = order.Items.FirstOrDefault(i => i.Id == returnRequest.OrderItemId);

        var returnPayload = new
        {
            order_id = $"{order.OrderNumber}-RET-{returnRequest.Id.ToString("N")[..8]}",
            order_date = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm"),
            // "pickup_*" is where the courier collects FROM (the shopper) - "shipping_*" is
            // where it's being returned TO (our warehouse). Opposite naming to a forward order.
            pickup_customer_name = string.IsNullOrWhiteSpace(buyer.FullName) ? "Customer" : buyer.FullName,
            pickup_last_name = "",
            pickup_address = pickupAddress.Line1 + (string.IsNullOrWhiteSpace(pickupAddress.Line2) ? "" : $", {pickupAddress.Line2}"),
            pickup_city = pickupAddress.City,
            pickup_state = pickupAddress.State,
            pickup_country = pickupAddress.Country,
            pickup_pincode = pickupAddress.Pincode,
            pickup_email = string.IsNullOrWhiteSpace(buyer.Email) ? "noemail@theauthfit.com" : buyer.Email,
            pickup_phone = customerPhoneDigits,
            shipping_customer_name = warehouse.ContactName,
            shipping_address = warehouse.Address + (string.IsNullOrWhiteSpace(warehouse.Address2) ? "" : $", {warehouse.Address2}"),
            shipping_city = warehouse.City,
            shipping_state = warehouse.State,
            shipping_country = warehouse.Country,
            shipping_pincode = warehouse.Pincode,
            shipping_email = string.IsNullOrWhiteSpace(warehouse.Email) ? "support@theauthfit.com" : warehouse.Email,
            shipping_phone = warehousePhoneDigits,
            order_items = new[]
            {
                new
                {
                    name = item?.ProductNameSnapshot ?? "Returned item",
                    sku = (item?.VariantId ?? Guid.NewGuid()).ToString("N")[..12],
                    units = item?.Quantity ?? 1,
                    selling_price = item?.UnitPrice ?? 0,
                    qc_enable = true // flags the item for a quality check on arrival at the warehouse
                }
            },
            payment_method = "Prepaid",
            sub_total = item?.LineTotal ?? 0,
            length = 30, breadth = 25, height = 8,
            weight = Math.Max(0.3m, 0.25m * (item?.Quantity ?? 1))
        };

        var createResponse = await _http.PostAsJsonAsync("orders/create/return", returnPayload);
        var createBody = await createResponse.Content.ReadAsStringAsync();
        if (!createResponse.IsSuccessStatusCode)
            throw new InvalidOperationException($"Shiprocket return-pickup creation failed ({(int)createResponse.StatusCode}): {createBody}");

        var created = JsonSerializer.Deserialize<ShiprocketCreateOrderResponse>(createBody, JsonOpts)
            ?? throw new InvalidOperationException($"Could not parse Shiprocket's return-order response: {createBody}");
        if (created.ShipmentId is null or 0)
            throw new InvalidOperationException($"Shiprocket didn't return a shipment id for the return pickup: {createBody}");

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
            // Same reasoning as the forward flow - admin can assign/retry from Shiprocket's own
            // dashboard if this transiently fails.
        }

        if (awbCode != null)
        {
            try
            {
                await _http.PostAsJsonAsync("courier/generate/pickup", new { shipment_id = new[] { created.ShipmentId } });
            }
            catch
            {
                // Retryable from Shiprocket's dashboard, same as the forward flow.
            }
        }

        return new ShiprocketReturnPickupResult(created.OrderId.ToString()!, awbCode, courierName);
    }

    // The pickup location's own pincode, needed as the "from" side of every serviceability
    // check - cached in-process the same way as the auth token (it almost never changes), so
    // a shopper typing into the "Check delivery" box doesn't trigger a Shiprocket
    // settings-lookup call on every keystroke's worth of checks.
    private static string? _cachedPickupPincode;
    private static DateTime _cachedPickupPincodeExpiresAt = DateTime.MinValue;
    private static readonly SemaphoreSlim PickupPincodeLock = new(1, 1);

    private async Task<string> GetPickupPincodeAsync()
    {
        if (_cachedPickupPincode != null && DateTime.UtcNow < _cachedPickupPincodeExpiresAt) return _cachedPickupPincode;

        await PickupPincodeLock.WaitAsync();
        try
        {
            if (_cachedPickupPincode != null && DateTime.UtcNow < _cachedPickupPincodeExpiresAt) return _cachedPickupPincode;

            var pickupLocationName = _config["Shiprocket:PickupLocation"];
            if (string.IsNullOrWhiteSpace(pickupLocationName))
                throw new InvalidOperationException("Shiprocket:PickupLocation is missing from appsettings.json.");

            var warehouse = await GetPickupLocationAddressAsync(pickupLocationName);
            if (string.IsNullOrWhiteSpace(warehouse.Pincode))
                throw new InvalidOperationException("The Shiprocket pickup location has no pincode set in the Shiprocket dashboard.");

            _cachedPickupPincode = warehouse.Pincode;
            _cachedPickupPincodeExpiresAt = DateTime.UtcNow.AddHours(12);
            return _cachedPickupPincode;
        }
        finally
        {
            PickupPincodeLock.Release();
        }
    }

    public async Task<PincodeServiceabilityResult> CheckServiceabilityAsync(string deliveryPincode)
    {
        // Deliberately ignores Shiprocket:TestMode, unlike every other method here - this is a
        // plain read-only lookup (no order, no AWB, no pickup gets created), so there's nothing
        // for test mode to protect against. Faking it would just make the "Check delivery" box
        // say "deliverable" for every pincode, which defeats the point of having it.
        var token = await GetTokenAsync();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var pickupPincode = await GetPickupPincodeAsync();

        // weight is a flat default (same one CreateShipmentAsync falls back to for a single
        // item) - serviceability can vary slightly by weight bracket, but without a cart in
        // hand yet (this is a product-page check, not a checkout one) there's no real weight
        // to send, and a single-item estimate is the right ballpark for "will someone deliver
        // here at all".
        var response = await _http.GetAsync(
            $"courier/serviceability/?pickup_postcode={pickupPincode}&delivery_postcode={deliveryPincode}&cod=0&weight=0.5");
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Shiprocket serviceability check failed ({(int)response.StatusCode}): {body}");

        var parsed = JsonSerializer.Deserialize<ShiprocketServiceabilityResponse>(body, JsonOpts);
        var couriers = parsed?.Data?.AvailableCourierCompanies;
        if (couriers is null || couriers.Count == 0)
            return new PincodeServiceabilityResult(false, null, false);

        // Shiprocket already returns these ranked by its own recommendation; picking the
        // cheapest as the one to show keeps this simple and avoids sorting on "etd", whose
        // format isn't guaranteed to sort correctly as a string (e.g. "10" before "2").
        var cheapest = couriers.OrderBy(c => c.Rate).First();
        var codAvailable = couriers.Any(c => c.CodAvailable == 1);

        return new PincodeServiceabilityResult(true, cheapest.EstimatedDeliveryDays, codAvailable);
    }

    private record ShiprocketPickupAddress(
        string ContactName, string Address, string? Address2, string City, string State,
        string Country, string Pincode, string? Email, string? Phone);

    /// <summary>
    /// Looks up the full address behind a named Shiprocket pickup location (e.g. "work") via
    /// Shiprocket's own settings API, so the return-order endpoint's "shipping_*" (return-to)
    /// fields can reuse the exact same address already set up in the Shiprocket dashboard for
    /// forward shipments, instead of that address being entered again in appsettings.json.
    /// Not cached - called only when a return is approved/retried, which is infrequent, and
    /// always reflects whatever is currently set in the Shiprocket dashboard.
    /// </summary>
    private async Task<ShiprocketPickupAddress> GetPickupLocationAddressAsync(string pickupLocationName)
    {
        var response = await _http.GetAsync("settings/company/pickup");
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Could not fetch Shiprocket pickup locations ({(int)response.StatusCode}): {body}");

        var parsed = JsonSerializer.Deserialize<ShiprocketPickupLocationsResponse>(body, JsonOpts)
            ?? throw new InvalidOperationException("Could not parse Shiprocket's pickup-locations response.");

        var match = parsed.Data?.ShippingAddress?.FirstOrDefault(a =>
            string.Equals(a.PickupLocation, pickupLocationName, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new InvalidOperationException(
                $"No Shiprocket pickup location named '{pickupLocationName}' was found. Check that Shiprocket:PickupLocation " +
                "in appsettings.json matches a pickup location's name exactly as it appears in your Shiprocket dashboard.");
        }

        return new ShiprocketPickupAddress(
            string.IsNullOrWhiteSpace(match.Name) ? "TheAuthFit" : match.Name,
            match.Address ?? "", match.Address2, match.City ?? "", match.State ?? "",
            string.IsNullOrWhiteSpace(match.Country) ? "India" : match.Country,
            match.Pincode ?? "", match.Email, match.Phone);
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

    private class ShiprocketPickupLocationsResponse
    {
        [JsonPropertyName("data")] public ShiprocketPickupLocationsData? Data { get; set; }
    }
    private class ShiprocketPickupLocationsData
    {
        [JsonPropertyName("shipping_address")] public List<ShiprocketPickupLocationEntry>? ShippingAddress { get; set; }
    }
    private class ShiprocketServiceabilityResponse
    {
        [JsonPropertyName("data")] public ShiprocketServiceabilityData? Data { get; set; }
    }
    private class ShiprocketServiceabilityData
    {
        [JsonPropertyName("available_courier_companies")] public List<ShiprocketCourierOption>? AvailableCourierCompanies { get; set; }
    }
    private class ShiprocketCourierOption
    {
        [JsonPropertyName("courier_name")] public string? CourierName { get; set; }
        // Shiprocket's serviceability API returns this as "etd" - kept as the raw string
        // (whatever shape it comes in, e.g. a day count or a date) and just shown to the
        // shopper as-is rather than parsed, since it's display-only here.
        [JsonPropertyName("etd")] public string? EstimatedDeliveryDays { get; set; }
        [JsonPropertyName("rate")] public decimal Rate { get; set; }
        [JsonPropertyName("cod")] public int? CodAvailable { get; set; }
    }

    private class ShiprocketPickupLocationEntry
    {
        [JsonPropertyName("pickup_location")] public string? PickupLocation { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("address")] public string? Address { get; set; }
        [JsonPropertyName("address_2")] public string? Address2 { get; set; }
        [JsonPropertyName("city")] public string? City { get; set; }
        [JsonPropertyName("state")] public string? State { get; set; }
        [JsonPropertyName("country")] public string? Country { get; set; }
        [JsonPropertyName("pin_code")] public string? Pincode { get; set; }
        [JsonPropertyName("email")] public string? Email { get; set; }
        [JsonPropertyName("phone")] public string? Phone { get; set; }
    }
}
