namespace Application.DTOs;

public class PaymentDto
{
    public string Id { get; set; }
    public string OrderId { get; set; }
    public decimal Amount { get; set; }
    public string PaymentMethod { get; set; }
    public string Method { get; set; }
    public string? Provider { get; set; }
    public string Status { get; set; }
    public DateTime? PaymentDate { get; set; }
    public string TransactionId { get; set; }
    public string GatewayTxnId { get; set; }
    public string? Authority { get; set; }
    public string? RefId { get; set; }
    public string? CardPanMasked { get; set; }
    public decimal? GatewayFee { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public DateTime? DueDate { get; set; }
    public string FinanceAccountId { get; set; }
    public string BranchId { get; set; }
}
