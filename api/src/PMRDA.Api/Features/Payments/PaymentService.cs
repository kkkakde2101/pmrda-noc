using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PMRDA.Api.Data;
using PMRDA.Api.Domain;

namespace PMRDA.Api.Features.Payments;

public sealed class PaymentService(
    AppDbContext db, RazorpayClient gateway, IOptions<RazorpayOptions> options, ILogger<PaymentService> logger)
{
    private readonly RazorpayOptions _opts = options.Value;

    /// <summary>
    /// Returns the order for a draft, creating one if needed. An unpaid order is reused, because the
    /// gateway accepts only one successful payment per order; that is what prevents double payment.
    /// </summary>
    public async Task<PaymentOrder> GetOrCreateOrderAsync(Guid draftRef, CancellationToken ct)
    {
        var existing = await db.PaymentOrders.AsNoTracking()
            .Where(o => o.DraftRef == draftRef && o.KeyId == _opts.KeyId && o.GatewayOrderId != null)
            .OrderByDescending(o => o.Id).FirstOrDefaultAsync(ct);

        if (existing is not null)
        {
            var current = await ReconcileAsync(existing.PublicId, force: true, ct) ?? existing;
            if (current.Status is PaymentStatus.Paid or PaymentStatus.Processing) return current;
            if (current.Status != PaymentStatus.Refunded && current.AmountPaise == _opts.FeeInPaise) return current;
        }

        var order = new PaymentOrder
        {
            PublicId = Guid.NewGuid(), DraftRef = draftRef, KeyId = _opts.KeyId,
            AmountPaise = _opts.FeeInPaise, CreatedAt = DateTime.UtcNow,
        };
        db.PaymentOrders.Add(order);
        await db.SaveChangesAsync(ct);

        var (created, raw) = await gateway.CreateOrderAsync(order.AmountPaise, order.PublicId.ToString("N"), ct);
        order.GatewayOrderId = created.Id;
        AddLog(order, "OrderCreated", raw);
        await db.SaveChangesAsync(ct);
        return order;
    }

    /// <summary>
    /// Sets our status from the gateway's Status API. This is the only code that can mark an order as paid;
    /// callbacks and webhooks merely trigger it.
    /// </summary>
    public async Task<PaymentOrder?> ReconcileAsync(Guid publicId, bool force, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            db.ChangeTracker.Clear();
            var order = await db.PaymentOrders.Include(o => o.Attempts).FirstOrDefaultAsync(o => o.PublicId == publicId, ct);
            if (order?.GatewayOrderId is null) return order;

            var now = DateTime.UtcNow;
            var settled = order.Status is PaymentStatus.Paid or PaymentStatus.Refunded;
            var checkedRecently = order.LastCheckedAt > now.AddSeconds(-2);
            if (!force && (settled || checkedRecently)) return order;

            var (payments, raw) = await gateway.GetOrderPaymentsAsync(order.GatewayOrderId, ct);
            Apply(order, payments.Items, now);
            order.LastCheckedAt = now;
            AddLog(order, "StatusApi", raw);

            try
            {
                await db.SaveChangesAsync(ct);
                return order;
            }
            catch (DbUpdateException) when (attempt < 4)
            {
                // The callback, webhook and status page can overlap; reload and apply again.
            }
        }
    }

    public async Task HandleCallbackAsync(Guid publicId, IReadOnlyDictionary<string, string> form, CancellationToken ct)
    {
        var order = await db.PaymentOrders.FirstOrDefaultAsync(o => o.PublicId == publicId, ct);
        if (order?.GatewayOrderId is null) return;

        var kind = "CallbackFailure";
        if (form.TryGetValue("razorpay_payment_id", out var paymentId) && form.TryGetValue("razorpay_signature", out var signature))
        {
            var valid = gateway.IsPaymentSignatureValid(order.GatewayOrderId, paymentId, signature);
            kind = valid ? "CallbackSignatureValid" : "CallbackSignatureInvalid";
            if (!valid) logger.LogWarning("Payment callback signature mismatch for {PublicId}", publicId);
        }
        db.PaymentLogs.Add(new PaymentLog
        {
            PaymentOrderId = order.Id, Kind = kind, Payload = JsonSerializer.Serialize(form), CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);

        await ReconcileAsync(publicId, force: true, ct);
    }

    /// <returns>False when the payload names no order of ours.</returns>
    public async Task<bool> HandleWebhookAsync(string gatewayOrderId, string rawBody, CancellationToken ct)
    {
        var order = await db.PaymentOrders.AsNoTracking().FirstOrDefaultAsync(o => o.GatewayOrderId == gatewayOrderId, ct);
        if (order is null) return false;

        db.PaymentLogs.Add(new PaymentLog
        {
            PaymentOrderId = order.Id, Kind = "Webhook", Payload = rawBody, CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(ct);
        await ReconcileAsync(order.PublicId, force: true, ct);
        return true;
    }

    private void Apply(PaymentOrder order, List<GatewayPayment> payments, DateTime now)
    {
        foreach (var p in payments)
        {
            var row = order.Attempts.FirstOrDefault(a => a.GatewayPaymentId == p.Id);
            if (row is null)
            {
                row = new PaymentAttempt { GatewayPaymentId = p.Id, CreatedAt = FromUnix(p.CreatedAt) };
                order.Attempts.Add(row);
            }
            row.Status = p.Status;
            row.AmountPaise = p.Amount;
            row.Method = p.Method;
            row.ErrorCode = p.ErrorCode;
            row.ErrorDescription = p.ErrorDescription;
            row.UpdatedAt = now;
        }

        GatewayPayment? Latest(string status) =>
            payments.Where(p => p.Status == status).MaxBy(p => p.CreatedAt);

        // Only "captured" counts as success.
        var captured = payments.FirstOrDefault(p => p.Status == "captured"
            && p.OrderId == order.GatewayOrderId && p.Amount == order.AmountPaise && p.Currency == order.Currency);
        if (captured is null && Latest("captured") is { } odd)
            logger.LogError("Captured payment {PaymentId} does not match order {PublicId}", odd.Id, order.PublicId);

        if (captured is not null)
        {
            order.Status = PaymentStatus.Paid;
            order.GatewayPaymentId = captured.Id;
            order.Method = captured.Method;
            order.PaidAt = FromUnix(captured.CreatedAt);
            order.ChallanNumber ??= $"PMRDA/CHALLAN/{order.PaidAt:yyyy}/{order.Id:D6}";
            order.ErrorDescription = null;
        }
        else if (Latest("refunded") is { } refunded)
        {
            order.Status = PaymentStatus.Refunded;
            order.GatewayPaymentId = refunded.Id;
        }
        else if (Latest("authorized") is { } authorized)
        {
            order.Status = PaymentStatus.Processing; // debited; auto-capture follows
            order.GatewayPaymentId = authorized.Id;
            order.ErrorDescription = null;
        }
        else if (payments.MaxBy(p => p.CreatedAt) is { } latest)
        {
            // A "created" attempt has no result from the bank yet. Retrying is safe: it reuses the same order.
            order.Status = latest.Status == "failed" ? PaymentStatus.Failed : PaymentStatus.Created;
            order.GatewayPaymentId = latest.Id;
            order.ErrorDescription = latest.ErrorDescription;
        }
    }

    private static void AddLog(PaymentOrder order, string kind, string payload) =>
        order.Logs.Add(new PaymentLog { Kind = kind, Payload = payload, CreatedAt = DateTime.UtcNow });

    private static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
}
