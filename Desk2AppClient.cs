using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

public class Desk2AppException(int status, string errorCode) : Exception($"desk2app: {status} {errorCode}")
{
    public int Status { get; } = status;
    public string ErrorCode { get; } = errorCode;
}

/// <summary>Typed HttpClient for the desk2app REST API. Server-side only.</summary>
public class Desk2AppClient(HttpClient http, IConfiguration config)
{
    private async Task<JsonElement> CallAsync(HttpMethod method, string path, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = payload is null ? null : JsonContent.Create(payload) };
        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            // desk2app errors look like {"error":{"code":"invalid_deep_link","message":"..."}}
            var code = "http_error";
            try
            {
                if (JsonDocument.Parse(body).RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("code", out var c))
                    code = c.GetString() ?? code;
            }
            catch (JsonException) { }
            throw new Desk2AppException((int)response.StatusCode, code);
        }
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    public Task<JsonElement> CreatePairingAsync(string userId, string? displayName = null) =>
        CallAsync(HttpMethod.Post, "/v1/pairing-tokens", new { userId, displayName });

    public Task<JsonElement> SendNotificationAsync(object fields) => CallAsync(HttpMethod.Post, "/v1/notifications", fields);

    public Task<JsonElement> RequestApprovalAsync(object fields) => CallAsync(HttpMethod.Post, "/v1/approvals", fields);

    public Task<JsonElement> GetApprovalAsync(string id) => CallAsync(HttpMethod.Get, $"/v1/approvals/{Uri.EscapeDataString(id)}");

    /// <summary>Verify the desk2app-signature header: t=&lt;unix&gt;,v1=&lt;hex HMAC-SHA256 of "&lt;t&gt;.&lt;raw body&gt;"&gt;.</summary>
    public JsonElement VerifyWebhook(string raw, string? header, int toleranceSeconds = 300)
    {
        var parts = (header ?? "").Split(',')
            .Select(p => p.Trim().Split('=', 2))
            .Where(kv => kv.Length == 2)
            .ToDictionary(kv => kv[0], kv => kv[1]);
        long.TryParse(parts.GetValueOrDefault("t"), out var t);
        if (t == 0 || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - t) > toleranceSeconds)
            throw new CryptographicException("stale or missing timestamp");
        var secret = config["DESK2APP_WEBHOOK_SECRET"] ?? "";
        var expected = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{t}.{raw}"))).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(parts.GetValueOrDefault("v1") ?? "")))
            throw new CryptographicException("bad signature");
        return JsonDocument.Parse(raw).RootElement.Clone();
    }
}
