using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using PMRDA.Api.Domain;

namespace PMRDA.Api.Features.Payments;

public sealed class StartPaymentInput
{
    [Required] public Guid? DraftRef { get; set; }
    [StringLength(200)] public string Name { get; set; } = "";
    [Required, RegularExpression("^[6-9]\\d{9}$")] public string Contact { get; set; } = "";
    [StringLength(200)] public string? Email { get; set; }
}

public sealed record PaymentConfigDto(bool Configured, long AmountPaise);
/// <summary>Checkout is null when the order is already paid or still being processed.</summary>
public sealed record StartPaymentDto(PaymentDto Payment, CheckoutDto? Checkout);
public sealed record CheckoutDto(string Url, Dictionary<string, string> Fields);
public sealed record PaymentDto(
    Guid Id, PaymentStatus Status, long AmountPaise, string? OrderId, string? PaymentId,
    string? ChallanNumber, string? Method, DateTime? PaidAt, string? Error);

// Anonymous because the portal still signs in with demo accounts that carry no API token. Nothing here trusts
// the caller: the server sets the fee, references are random GUIDs, and status comes from the gateway.
[ApiController, AllowAnonymous, Route("api/payments")]
public sealed class PaymentsController(
    PaymentService payments, RazorpayClient gateway, IOptions<RazorpayOptions> options, ILogger<PaymentsController> logger) : ControllerBase
{
    private readonly RazorpayOptions _opts = options.Value;

    [HttpGet("config")]
    public PaymentConfigDto Config() => new(_opts.IsConfigured, _opts.FeeInPaise);

    [HttpPost("orders")]
    public async Task<ActionResult<StartPaymentDto>> Start([FromBody] StartPaymentInput input, CancellationToken ct)
    {
        if (!_opts.IsConfigured)
            return Problem("Online payment is not set up on this server yet.", statusCode: 503);

        PaymentOrder order;
        try
        {
            order = await payments.GetOrCreateOrderAsync(input.DraftRef!.Value, ct);
        }
        catch (GatewayException e)
        {
            logger.LogError(e, "Could not start payment");
            return Problem("The payment gateway is not responding. No money has been taken. Please try again.", statusCode: 502);
        }

        if (order.Status is PaymentStatus.Paid or PaymentStatus.Processing)
            return new StartPaymentDto(Map(order), null);

        var site = _opts.PublicBaseUrl.TrimEnd('/');
        var fields = new Dictionary<string, string>
        {
            ["key_id"] = _opts.KeyId,
            ["order_id"] = order.GatewayOrderId!,
            ["amount"] = order.AmountPaise.ToString(),
            ["currency"] = order.Currency,
            ["name"] = _opts.MerchantName,
            ["description"] = "Tree Cutting NOC deposit",
            ["prefill[name]"] = input.Name,
            ["prefill[contact]"] = input.Contact,
            ["prefill[email]"] = input.Email ?? "",
            ["notes[reference]"] = order.PublicId.ToString("N"),
            ["callback_url"] = $"{site}/api/payments/callback/{order.PublicId}",
            ["cancel_url"] = $"{site}/payment/{order.PublicId}",
        };
        return new StartPaymentDto(Map(order), new CheckoutDto($"{_opts.ApiBaseUrl.TrimEnd('/')}/v1/checkout/embedded", fields));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<PaymentDto>> Status(Guid id, CancellationToken ct)
    {
        try
        {
            var order = await payments.ReconcileAsync(id, force: false, ct);
            return order is null ? NotFound() : Map(order);
        }
        catch (GatewayException e)
        {
            logger.LogError(e, "Status check failed for {PublicId}", id);
            return Problem("The bank could not confirm the payment status just now.", statusCode: 502);
        }
    }

    /// <summary>The gateway makes the citizen's browser POST here after a success or a failure.</summary>
    [HttpPost("callback/{id:guid}"), RequestSizeLimit(64 * 1024)]
    public async Task<IActionResult> Callback(Guid id, CancellationToken ct)
    {
        try
        {
            var form = Request.HasFormContentType ? await Request.ReadFormAsync(ct) : FormCollection.Empty;
            await payments.HandleCallbackAsync(id, form.ToDictionary(f => f.Key, f => f.Value.ToString()), ct);
        }
        catch (GatewayException e)
        {
            // The result page keeps asking for the status, so still send the citizen there.
            logger.LogError(e, "Could not confirm callback for {PublicId}", id);
        }
        return Redirect($"{_opts.PublicBaseUrl.TrimEnd('/')}/payment/{id}");
    }

    [HttpPost("webhook"), RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> Webhook(CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        var raw = buffer.ToArray();

        if (!gateway.IsWebhookSignatureValid(raw, Request.Headers["X-Razorpay-Signature"].ToString()))
        {
            logger.LogWarning("Rejected payment webhook with an invalid signature");
            return BadRequest();
        }

        using var doc = JsonDocument.Parse(raw);
        var orderId = Find(doc.RootElement, "payload", "payment", "entity", "order_id")
                   ?? Find(doc.RootElement, "payload", "order", "entity", "id");
        if (orderId is null) return Ok();

        try
        {
            await payments.HandleWebhookAsync(orderId, Encoding.UTF8.GetString(raw), ct);
            return Ok();
        }
        catch (GatewayException e)
        {
            logger.LogError(e, "Could not confirm webhook for {OrderId}", orderId);
            return StatusCode(503); // a non-2xx reply makes the gateway deliver it again
        }
    }

    private static string? Find(JsonElement e, params string[] path)
    {
        foreach (var name in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out e)) return null;
        return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
    }

    private static PaymentDto Map(PaymentOrder o) => new(
        o.PublicId, o.Status, o.AmountPaise, o.GatewayOrderId, o.GatewayPaymentId, o.ChallanNumber, o.Method,
        o.PaidAt is { } paid ? DateTime.SpecifyKind(paid, DateTimeKind.Utc) : null, o.ErrorDescription);
}
