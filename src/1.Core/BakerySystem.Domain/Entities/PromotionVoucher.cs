namespace BakerySystem.Domain.Entities;

public class PromotionVoucher
{
    public int VoucherID { get; set; }
    public int PromotionID { get; set; }
    public string VoucherCode { get; set; } = string.Empty;
    public string VoucherName { get; set; } = string.Empty;
    public string VoucherType { get; set; } = "Invoice"; // "Invoice" | "Customer"
    public decimal MinOrderAmount { get; set; } = 0;
    public decimal DiscountPercent { get; set; } = 0;
    public decimal? DiscountAmount { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public decimal? MinCustomerTotalSpent { get; set; }
    public int? UsageLimit { get; set; }
    public int UsedCount { get; set; } = 0;
    public string Status { get; set; } = "Active"; // "Active" | "Inactive"

    // Navigation Properties
    public virtual Promotion Promotion { get; set; } = null!;
    public virtual ICollection<Order> Orders { get; set; } = new List<Order>();
}
