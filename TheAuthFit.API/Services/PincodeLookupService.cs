using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TheAuthFit.API.Services;

public record PincodeLocation(string? City, string? State);

/// <summary>
/// Resolves a 6-digit Indian pincode to a local place name and state, using India Post's free
/// public lookup (api.postalpincode.in) - no API key needed. Used only to show the shopper
/// something like "Bandra West, Maharashtra" next to the pincode they typed in the "Check
/// delivery" box; Shiprocket's own serviceability API doesn't return a location name. Deliberately
/// uses each post office's own "Name" rather than its "District" - a district/city can cover many
/// pincodes and many distinct towns or neighbourhoods within it, so the district name alone would
/// read as far less specific than the pincode the shopper actually typed. A clean miss here (bad
/// pincode, no post office on file, the lookup API being unreachable) just means no location line
/// is shown - it never blocks or fails the serviceability check itself, which is the part that
/// actually matters.
/// </summary>
public interface IPincodeLookupService
{
    Task<PincodeLocation?> GetLocationAsync(string pincode);
}

public class PincodeLookupService : IPincodeLookupService
{
    private readonly HttpClient _http;
    private readonly ILogger<PincodeLookupService> _logger;

    public PincodeLookupService(IHttpClientFactory httpClientFactory, ILogger<PincodeLookupService> logger)
    {
        _http = httpClientFactory.CreateClient();
        _logger = logger;
    }

    public async Task<PincodeLocation?> GetLocationAsync(string pincode)
    {
        try
        {
            var response = await _http.GetAsync($"https://api.postalpincode.in/pincode/{pincode}");
            if (!response.IsSuccessStatusCode) return null;

            var body = await response.Content.ReadFromJsonAsync<List<PostalPincodeApiResult>>();
            var offices = body?.FirstOrDefault()?.PostOffice;
            if (offices is null || offices.Count == 0) return null;

            // A pincode can list several post offices covering the same small area (a delivery
            // office plus one or more non-delivery branch/sub offices) - they share District and
            // State, but the delivery office's own Name is the one that best matches what a
            // shopper would actually call the area, so it's preferred when the field is present.
            var office = offices.FirstOrDefault(o => string.Equals(o.DeliveryStatus, "Delivery", StringComparison.OrdinalIgnoreCase))
                ?? offices[0];

            var localName = CleanOfficeName(office.Name);
            return new PincodeLocation(localName ?? office.District, office.State);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pincode location lookup failed for {Pincode}", pincode);
            return null;
        }
    }

    /// <summary>Post office names come back like "Bandra West S.O" or "Worli H.O" - the
    /// S.O/B.O/H.O suffix (Sub/Branch/Head Office) is postal jargon, not part of the place
    /// name, so it's trimmed off before showing it to a shopper.</summary>
    private static string? CleanOfficeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Regex.Replace(name, @"\s+(S\.?O\.?|B\.?O\.?|H\.?O\.?)$", "", RegexOptions.IgnoreCase).Trim();
    }

    private class PostalPincodeApiResult
    {
        [JsonPropertyName("Status")] public string? Status { get; set; }
        [JsonPropertyName("PostOffice")] public List<PostOfficeEntry>? PostOffice { get; set; }
    }

    private class PostOfficeEntry
    {
        [JsonPropertyName("Name")] public string? Name { get; set; }
        [JsonPropertyName("DeliveryStatus")] public string? DeliveryStatus { get; set; }
        [JsonPropertyName("District")] public string? District { get; set; }
        [JsonPropertyName("State")] public string? State { get; set; }
    }
}
