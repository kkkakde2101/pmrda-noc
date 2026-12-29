using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace PMRDA.Api.Features.Payments;

public sealed class RazorpayOptions
{
    public string KeyId { get; set; } = "";
    public string KeySecret { get; set; } = "";
    public string WebhookSecret { get; set; } = "";
    public string ApiBaseUrl { get; set; } = "https://api.razorpay.com";
    /// <summary>Address the citizen uses to open the portal, e.g. https://noc.example.gov.in</summary>
    public string PublicBaseUrl { get; set; } = "";
    public string MerchantName { get; set; } = "PMRDA Tree Authority";
    public long FeeInPaise { get; set; } = 200000;

    public bool IsConfigured => KeyId != "" && KeySecret != "" && PublicBaseUrl != "";
}

public sealed record GatewayOrder(string Id, long Amount, string Currency, string Status);
public sealed record GatewayPayment(
    string Id, long Amount, string Currency, string Status, string? OrderId,
    string? Method, string? ErrorCode, string? ErrorDescription, long CreatedAt);
public sealed record GatewayPaymentList(List<GatewayPayment> Items);

public sealed class GatewayException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>HDFC Collect Now runs on the Razorpay API; this wraps the calls listed in the integration kit.</summary>
public sealed class RazorpayClient
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly HttpClient _http;
    private readonly RazorpayOptions _opts;

    public RazorpayClient(HttpClient http, IOptions<RazorpayOptions> opts)
    {
        _opts = opts.Value;
        _http = http;
        _http.BaseAddress = new Uri(_opts.ApiBaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(10);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_opts.KeyId}:{_opts.KeySecret}")));
    }

    public Task<(GatewayOrder Value, string Raw)> CreateOrderAsync(long amountPaise, string receipt, CancellationToken ct) =>
        SendAsync<GatewayOrder>(new HttpRequestMessage(HttpMethod.Post, "v1/orders")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["amount"] = amountPaise.ToString(),
                ["currency"] = "INR",
                ["receipt"] = receipt,
                ["payment_capture"] = "1",
            }),
        }, ct);

    public Task<(GatewayPaymentList Value, string Raw)> GetOrderPaymentsAsync(string orderId, CancellationToken ct) =>
        SendAsync<GatewayPaymentList>(
            new HttpRequestMessage(HttpMethod.Get, $"v1/orders/{Uri.EscapeDataString(orderId)}/payments"), ct);

    /// <summary>Signature = HMAC-SHA256(order_id|payment_id, key secret). Pass our stored order id, not the posted one.</summary>
    public bool IsPaymentSignatureValid(string storedOrderId, string paymentId, string signature) =>
        IsHmacValid(Encoding.UTF8.GetBytes($"{storedOrderId}|{paymentId}"), _opts.KeySecret, signature);

    public bool IsWebhookSignatureValid(byte[] rawBody, string signature) =>
        IsHmacValid(rawBody, _opts.WebhookSecret, signature);

    private static bool IsHmacValid(byte[] message, string secret, string signature)
    {
        if (secret == "") return false;
        var expected = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(signature));
    }

    private async Task<(T Value, string Raw)> SendAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            try
            {
                using var response = await _http.SendAsync(request, ct);
                var raw = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode)
                    throw new GatewayException($"Gateway returned {(int)response.StatusCode} for {request.RequestUri?.AbsolutePath}: {raw}");
                return (JsonSerializer.Deserialize<T>(raw, Json) ?? throw new JsonException("Empty response."), raw);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException
                                      || (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                throw new GatewayException("The payment gateway could not be reached or sent an unreadable reply.", e);
            }
        }
    }
}
