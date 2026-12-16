using BakerySystem.Domain.Entities;
using BakerySystem.Domain.Enums;
using BakerySystem.MobileApp.Api;

namespace BakerySystem.MobileApp.Services;

public class CartItem
{
    public int ProductID { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string ImageURL { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; } = 1;
    public int MaxStock { get; set; } = 999;

    public decimal SubTotal => UnitPrice * Quantity;
}

public class CartService
{
    private readonly MobileApiClient _apiClient;

    public event Action? OnChange;

    public List<CartItem> Items { get; private set; } = new();
    public string AppliedVoucherCode { get; private set; } = string.Empty;
    private int? AppliedPromotionId { get; set; }
    private Promotion? appliedPromotion;
    public int? AppliedVoucherId { get; private set; }
    public PromotionVoucher? AppliedVoucher { get; private set; }
    public decimal DiscountPercent { get; private set; } = 0;
    public decimal? FixedDiscountAmount { get; private set; }
    public decimal MaxDiscountAmount { get; private set; } = 0;
    public decimal MinOrderAmount { get; private set; } = 0;

    public string DiscountDisplayLabel => FixedDiscountAmount is > 0
        ? $"{FixedDiscountAmount.Value:N0}đ"
        : $"{DiscountPercent:0.##}%";

    public CartService(MobileApiClient apiClient)
    {
        _apiClient = apiClient;
    }

    public int TotalItemsCount => Items.Sum(i => i.Quantity);

    public decimal SubTotalAmount => Items.Sum(i => i.SubTotal);

    public bool IsVoucherEligible => !string.IsNullOrEmpty(AppliedVoucherCode) && (MinOrderAmount <= 0 || SubTotalAmount >= MinOrderAmount);
    public decimal RemainingForVoucher => Math.Max(0, MinOrderAmount - SubTotalAmount);

    public decimal InvoiceDiscountAmount
    {
        get
        {
            if (AppliedVoucher is { } v)
            {
                if (SubTotalAmount < v.MinOrderAmount)
                    return 0;

                decimal discount;
                if (v.DiscountAmount is > 0)
                {
                    discount = v.DiscountAmount.Value;
                }
                else
                {
                    discount = SubTotalAmount * (v.DiscountPercent / 100m);
                    if (v.MaxDiscountAmount is > 0 && discount > v.MaxDiscountAmount.Value)
                        discount = v.MaxDiscountAmount.Value;
                }

                return Math.Min(SubTotalAmount, Math.Round(discount, 0));
            }

            var invoicePromotion = appliedPromotion?.PromotionInvoice;
            if (invoicePromotion is null || SubTotalAmount < invoicePromotion.MinOrderAmount)
                return 0;

            decimal legacyDiscount;
            if (invoicePromotion.DiscountAmount is > 0)
            {
                legacyDiscount = invoicePromotion.DiscountAmount.Value;
            }
            else
            {
                legacyDiscount = SubTotalAmount * (invoicePromotion.DiscountPercent / 100m);
                if (invoicePromotion.MaxDiscountAmount is > 0 && legacyDiscount > invoicePromotion.MaxDiscountAmount.Value)
                    legacyDiscount = invoicePromotion.MaxDiscountAmount.Value;
            }

            return Math.Min(SubTotalAmount, Math.Round(legacyDiscount, 0));
        }
    }

    public decimal ProductDiscountAmount
    {
        get
        {
            if (appliedPromotion is null || appliedPromotion.PromotionProducts.Count == 0)
                return 0;

            decimal discountTotal = 0;
            foreach (var item in Items)
            {
                var condition = appliedPromotion.PromotionProducts
                    .FirstOrDefault(product => product.ProductID == item.ProductID);
                if (condition is null)
                    continue;

                discountTotal += CalculateProductLineDiscount(condition, item.SubTotal, item.Quantity);
            }

            return Math.Min(Math.Max(0, SubTotalAmount - InvoiceDiscountAmount), discountTotal);
        }
    }

    public decimal DiscountAmount => Math.Min(SubTotalAmount, InvoiceDiscountAmount + ProductDiscountAmount);

    public decimal FinalAmount => Math.Max(0, SubTotalAmount - DiscountAmount);

    public Promotion? AppliedPromotion => appliedPromotion;

    public decimal GetProductDiscountPercent(int productId) => appliedPromotion?.PromotionProducts
        .FirstOrDefault(item => item.ProductID == productId)?.DiscountPercent ?? 0;

    public decimal GetProductDiscountAmount(int productId, decimal lineSubtotal, int quantity = 1)
    {
        var condition = appliedPromotion?.PromotionProducts
            .FirstOrDefault(item => item.ProductID == productId);
        if (condition is null || lineSubtotal <= 0)
            return 0;

        return CalculateProductLineDiscount(condition, lineSubtotal, quantity);
    }

    public static decimal CalculateProductLineDiscount(PromotionProduct condition, decimal lineSubtotal, int quantity = 1)
    {
        if (lineSubtotal <= 0 || quantity <= 0)
            return 0;

        decimal discount;
        if (condition.DiscountAmount is > 0)
        {
            discount = condition.DiscountAmount.Value * quantity;
        }
        else
        {
            discount = lineSubtotal * condition.DiscountPercent / 100m;
            if (condition.MaxDiscountAmount is > 0)
                discount = Math.Min(discount, condition.MaxDiscountAmount.Value);
        }

        return Math.Min(lineSubtotal, Math.Round(discount, 0, MidpointRounding.AwayFromZero));
    }

    public string AppliedPromotionSummary
    {
        get
        {
            if (appliedPromotion is null)
                return string.Empty;

            var summaries = new List<string>();
            if (AppliedVoucher is { } v)
            {
                if (v.DiscountAmount is > 0)
                {
                    summaries.Add($"giảm {v.DiscountAmount.Value:N0}đ đơn từ {v.MinOrderAmount:N0}đ");
                }
                else
                {
                    var cap = v.MaxDiscountAmount is > 0
                        ? $" (tối đa {v.MaxDiscountAmount.Value:N0}đ)"
                        : string.Empty;
                    summaries.Add($"giảm {v.DiscountPercent:0.##}% đơn từ {v.MinOrderAmount:N0}đ{cap}");
                }
            }
            else if (appliedPromotion.PromotionInvoice is { } invoice)
            {
                if (invoice.DiscountAmount is > 0)
                {
                    summaries.Add($"giảm {invoice.DiscountAmount.Value:N0}đ đơn từ {invoice.MinOrderAmount:N0}đ");
                }
                else
                {
                    var cap = invoice.MaxDiscountAmount is > 0
                        ? $" (tối đa {invoice.MaxDiscountAmount.Value:N0}đ)"
                        : string.Empty;
                    summaries.Add($"giảm {invoice.DiscountPercent:0.##}% đơn từ {invoice.MinOrderAmount:N0}đ{cap}");
                }
            }

            if (appliedPromotion.PromotionProducts.Count > 0)
            {
                var names = string.Join(", ", appliedPromotion.PromotionProducts
                    .Select(item => item.Product?.ProductName)
                    .Where(name => !string.IsNullOrWhiteSpace(name)));
                var percent = appliedPromotion.PromotionProducts.First().DiscountPercent;
                var productCap = appliedPromotion.PromotionProducts.First().MaxDiscountAmount;
                var cap = productCap is > 0
                    ? $" (tối đa {productCap.Value:N0}đ/bánh)"
                    : string.Empty;
                summaries.Add($"giảm {percent:0.##}% cho {names}{cap}");
            }

            return string.Join("; ", summaries);
        }
    }

    public void AddItem(Product product, int quantity = 1)
    {
        if (product.Quantity <= 0) return;

        var existing = Items.FirstOrDefault(i => i.ProductID == product.ProductID);
        if (existing != null)
        {
            existing.MaxStock = product.Quantity;
            existing.Quantity = Math.Min(existing.Quantity + quantity, product.Quantity);
        }
        else
        {
            var rawImg = !string.IsNullOrWhiteSpace(product.ImageURL) ? product.ImageURL.Trim() : "/assets/images/products/default-bakery.svg";
            string resolvedImg = rawImg;
            if (!rawImg.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && 
                !rawImg.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                resolvedImg = rawImg.Replace('\\', '/').TrimStart('/');
                if (resolvedImg.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
                {
                    resolvedImg = resolvedImg["wwwroot/".Length..];
                }

                resolvedImg = resolvedImg.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
                    ? $"/{resolvedImg}"
                    : "/assets/images/products/default-bakery.svg";
            }

            Items.Add(new CartItem
            {
                ProductID = product.ProductID,
                ProductName = product.ProductName,
                ImageURL = resolvedImg,
                UnitPrice = product.Price,
                Quantity = Math.Min(quantity, product.Quantity),
                MaxStock = product.Quantity
            });
        }
        NotifyStateChanged();
    }

    public void UpdateQuantity(int productId, int delta)
    {
        var item = Items.FirstOrDefault(i => i.ProductID == productId);
        if (item != null)
        {
            if (delta > 0 && item.Quantity >= item.MaxStock)
            {
                return; // Đã đạt số lượng tồn kho tối đa
            }

            item.Quantity += delta;
            if (item.Quantity <= 0)
            {
                Items.Remove(item);
            }
            NotifyStateChanged();
        }
    }

    public void RemoveItem(int productId)
    {
        Items.RemoveAll(i => i.ProductID == productId);
        NotifyStateChanged();
    }

    public void Clear()
    {
        Items.Clear();
        AppliedVoucherCode = string.Empty;
        AppliedPromotionId = null;
        appliedPromotion = null;
        AppliedVoucherId = null;
        AppliedVoucher = null;
        DiscountPercent = 0;
        FixedDiscountAmount = null;
        MaxDiscountAmount = 0;
        MinOrderAmount = 0;
        NotifyStateChanged();
    }

    public void RemoveVoucher()
    {
        AppliedVoucherCode = string.Empty;
        AppliedPromotionId = null;
        appliedPromotion = null;
        AppliedVoucherId = null;
        AppliedVoucher = null;
        DiscountPercent = 0;
        FixedDiscountAmount = null;
        MaxDiscountAmount = 0;
        MinOrderAmount = 0;
        NotifyStateChanged();
    }

    public bool ApplyVoucher(Promotion promo, PromotionVoucher voucher)
    {
        AppliedVoucherCode = voucher.VoucherCode;
        AppliedPromotionId = promo.PromotionID;
        appliedPromotion = promo;
        AppliedVoucherId = voucher.VoucherID;
        AppliedVoucher = voucher;
        DiscountPercent = voucher.DiscountPercent;
        FixedDiscountAmount = voucher.DiscountAmount is > 0 ? voucher.DiscountAmount.Value : null;
        MaxDiscountAmount = voucher.MaxDiscountAmount ?? 0;
        MinOrderAmount = voucher.MinOrderAmount;
        NotifyStateChanged();
        return true;
    }

    public bool ApplyPromotion(Promotion promo)
    {
        var activeVouchers = promo.Vouchers
            .Where(v => v.Status == PromotionStatus.Active)
            .ToList();
        if (activeVouchers.Count == 1)
            return ApplyVoucher(promo, activeVouchers[0]);

        if (promo.PromotionInvoice is null && promo.PromotionProducts.Count == 0 && activeVouchers.Count == 0)
            return false;

        if (activeVouchers.Count > 1)
            return ApplyVoucher(promo, activeVouchers[0]);

        AppliedVoucherCode = promo.PromotionCode;
        AppliedPromotionId = promo.PromotionID;
        appliedPromotion = promo;
        AppliedVoucherId = null;
        AppliedVoucher = null;
        DiscountPercent = promo.PromotionInvoice?.DiscountPercent
            ?? promo.PromotionProducts.FirstOrDefault()?.DiscountPercent
            ?? 0;
        FixedDiscountAmount = promo.PromotionInvoice?.DiscountAmount is > 0
            ? promo.PromotionInvoice.DiscountAmount.Value
            : promo.PromotionProducts.FirstOrDefault()?.DiscountAmount is > 0
                ? promo.PromotionProducts.First().DiscountAmount!.Value
                : null;
        MaxDiscountAmount = promo.PromotionInvoice?.MaxDiscountAmount
            ?? promo.PromotionProducts.FirstOrDefault()?.MaxDiscountAmount
            ?? 0;
        MinOrderAmount = promo.PromotionInvoice?.MinOrderAmount ?? 0;
        NotifyStateChanged();
        return true;
    }

    public async Task<bool> ApplyVoucherAsync(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;

        var normalized = code.Trim().ToUpperInvariant();
        var promo = await _apiClient.FindPromotionAsync(normalized);
        if (promo is null)
            return false;

        var matchedVoucher = promo.Vouchers.FirstOrDefault(v =>
            v.Status == PromotionStatus.Active &&
            string.Equals(v.VoucherCode, normalized, StringComparison.OrdinalIgnoreCase));
        if (matchedVoucher is not null)
            return ApplyVoucher(promo, matchedVoucher);

        return ApplyPromotion(promo);
    }

    public Task<Order?> PlaceOrderAsync(string receiverName, string phone, string address, string note, string paymentMethod)
    {
        return PlaceOrderAsync(null, receiverName, phone, address, note, paymentMethod);
    }

    public async Task<Order?> PlaceOrderAsync(int? customerId, string receiverName, string phone, string address, string note, string paymentMethod)
    {
        if (!Items.Any()) return null;

        var request = new CreateMobileOrderRequest(
            customerId,
            receiverName,
            phone,
            address,
            note,
            paymentMethod,
            SubTotalAmount,
            DiscountAmount,
            FinalAmount,
            AppliedPromotionId,
            Items.Select(item => new CreateMobileOrderLine(
                item.ProductID,
                item.Quantity,
                item.UnitPrice,
                item.SubTotal)).ToList(),
            AppliedVoucherId);

        var order = await _apiClient.CreateOrderAsync(request);
        if (order != null)
            Clear();
        return order;
    }

    public Task<bool> CancelOrderAsync(int orderId, int? customerId = null) =>
        _apiClient.CancelOrderAsync(orderId, customerId);

    public Task<bool> ConfirmReceivedOrderAsync(int orderId, int? customerId = null) =>
        _apiClient.ConfirmReceivedOrderAsync(orderId, customerId);

    public void ReOrder(Order order)
    {
        if (order.OrderDetails == null || !order.OrderDetails.Any()) return;

        foreach (var detail in order.OrderDetails)
        {
            if (detail.Product != null && detail.Product.IsActive && detail.Product.Quantity > 0)
            {
                AddItem(detail.Product, Math.Min(detail.Quantity, detail.Product.Quantity));
            }
        }
    }

    private void NotifyStateChanged() => OnChange?.Invoke();

}
