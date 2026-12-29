namespace PMRDA.Api.Domain;

public enum PaymentStatus { Created, Processing, Paid, Failed, Refunded }

/// <summary>One gateway order. Amount and status are only ever set by the server, never from the browser.</summary>
public class PaymentOrder
{
    public int Id { get; set; }
    /// <summary>Unguessable reference used in URLs, and as the gateway "receipt".</summary>
    public Guid PublicId { get; set; }
    /// <summary>Identifies the browser draft being paid for, so a retry reuses the same gateway order.</summary>
    public Guid DraftRef { get; set; }
    public string KeyId { get; set; } = "";
    public string? GatewayOrderId { get; set; }
    public long AmountPaise { get; set; }
    public string Currency { get; set; } = "INR";
    public PaymentStatus Status { get; set; }
    public string? GatewayPaymentId { get; set; }
    public string? ChallanNumber { get; set; }
    public string? Method { get; set; }
    public string? ErrorDescription { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? PaidAt { get; set; }
    public DateTime? LastCheckedAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public List<PaymentAttempt> Attempts { get; set; } = [];
    public List<PaymentLog> Logs { get; set; } = [];
}

/// <summary>Every payment tried against an order, including failed ones (required by the bank's audit).</summary>
public class PaymentAttempt
{
    public int Id { get; set; }
    public int PaymentOrderId { get; set; }
    public string GatewayPaymentId { get; set; } = "";
    public string Status { get; set; } = "";
    public long AmountPaise { get; set; }
    public string? Method { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorDescription { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>Request/response log of gateway traffic (required by the bank's audit). Never holds API secrets.</summary>
public class PaymentLog
{
    public long Id { get; set; }
    public int PaymentOrderId { get; set; }
    public string Kind { get; set; } = "";
    public string Payload { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
