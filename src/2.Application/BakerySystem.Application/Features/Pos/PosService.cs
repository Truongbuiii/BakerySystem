using BakerySystem.Application.Common.Interfaces;
using BakerySystem.Domain.Entities;
using BakerySystem.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BakerySystem.Application.Features.Pos;

public sealed class PosCatalog
{
    public List<Category> Categories { get; init; } = [];
    public List<Product> Products { get; init; } = [];
    public List<Promotion> Promotions { get; init; } = [];
}

public sealed class PosOrderLine
{
    public int ProductID { get; init; }
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal SubTotal { get; init; }
}

public sealed class PosService(IBakeryDbContext db)
{
    public async Task<PosCatalog> GetCatalogAsync(CancellationToken ct = default)
    {
        var categories = await db.Categories
            .Where(c => c.IsActive)
            .OrderBy(c => c.CategoryName)
            .ToListAsync(ct);

        var products = await db.Products
            .Include(p => p.Category)
            .Where(p => p.IsActive && (p.Category == null || p.Category.IsActive))
            .OrderBy(p => p.ProductName)
            .ToListAsync(ct);

        var today = DateTime.Today;
        var promotions = await db.Promotions
            .Include(p => p.PromotionInvoice)
            .Include(p => p.Vouchers)
            .Include(p => p.PromotionProducts).ThenInclude(pp => pp.Product)
            .Where(p => p.Status == PromotionStatus.Active
                     && p.StartDate <= today
                     && p.EndDate >= today
                     && (p.Vouchers.Any(v => v.Status == PromotionStatus.Active && (v.UsageLimit == null || v.UsedCount < v.UsageLimit))
                         || p.PromotionProducts.Any()
                         || (p.PromotionInvoice != null
                             && (p.PromotionInvoice.UsageLimit == null
                                 || p.PromotionInvoice.UsedCount < p.PromotionInvoice.UsageLimit))))
            .OrderByDescending(p => p.StartDate)
            .ToListAsync(ct);

        return new PosCatalog
        {
            Categories = categories,
            Products = products,
            Promotions = promotions
        };
    }

    public Task<Customer?> FindCustomerByPhoneAsync(string phone, CancellationToken ct = default)
    {
        var normalizedPhone = phone.Trim().Replace(" ", "").Replace(".", "").Replace("-", "");
        return db.Customers
            .Include(c => c.Account)
            .FirstOrDefaultAsync(c => c.Phone != null
                && c.Phone.Replace(" ", "").Replace(".", "").Replace("-", "") == normalizedPhone, ct);
    }

    public async Task<Customer> CreateCustomerAsync(
        string lastName,
        string firstName,
        string phone,
        CancellationToken ct = default)
    {
        var customer = new Customer
        {
            LastName = lastName.Trim(),
            FirstName = string.IsNullOrWhiteSpace(firstName) ? "Khách tại quầy" : firstName.Trim(),
            Phone = phone.Trim(),
            Address = "Mua trực tiếp tại tiệm bánh",
            AccountID = null
        };

        db.Customers.Add(customer);
        await db.SaveChangesAsync(ct);
        return customer;
    }

    public Task<Promotion?> FindPromotionAsync(string code, CancellationToken ct = default)
    {
        var normalized = code.Trim().ToUpper();
        return db.Promotions
            .Include(p => p.PromotionInvoice)
            .Include(p => p.Vouchers)
            .Include(p => p.PromotionProducts).ThenInclude(pp => pp.Product)
            .FirstOrDefaultAsync(p => p.Status == PromotionStatus.Active
                && (p.Vouchers.Any(v => v.Status == PromotionStatus.Active && v.VoucherCode.ToUpper() == normalized)
                    || p.PromotionCode.ToUpper() == normalized), ct);
    }

    public async Task<decimal> GetCustomerTotalSpentAsync(int customerId, CancellationToken ct = default) =>
        await db.Orders.AsNoTracking()
            .Where(o => o.CustomerID == customerId && o.Status == OrderStatus.Completed)
            .SumAsync(o => (decimal?)o.FinalAmount, ct) ?? 0m;

    public async Task<int?> GetEmployeeIdByUsernameAsync(string? username, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username))
            return null;

        var employee = await db.Employees
            .Include(e => e.Account)
            .FirstOrDefaultAsync(e => e.Account.Username == username, ct);
        return employee?.EmployeeID;
    }

    public async Task<Order> CreateOrderAsync(
        Customer? selectedCustomer,
        int? employeeId,
        IReadOnlyCollection<PosOrderLine> lines,
        int? promotionId,
        decimal totalAmount,
        decimal discountAmount,
        decimal finalAmount,
        string paymentMethod,
        int? voucherId = null,
        CancellationToken ct = default)
    {
        var customer = selectedCustomer
            ?? await db.Customers.FirstOrDefaultAsync(c => c.AccountID == null && c.Phone == null, ct);

        if (customer == null)
        {
            customer = new Customer
            {
                LastName = "Khách",
                FirstName = "vãng lai",
                Address = "Mua trực tiếp tại tiệm bánh",
                AccountID = null
            };
            db.Customers.Add(customer);
            await db.SaveChangesAsync(ct);
        }

        var productIds = lines.Select(line => line.ProductID).ToArray();
        var stockById = await db.Products
            .Where(p => productIds.Contains(p.ProductID))
            .ToDictionaryAsync(p => p.ProductID, ct);

        foreach (var line in lines)
        {
            if (!stockById.TryGetValue(line.ProductID, out var product)
                || product.Quantity < line.Quantity)
            {
                throw new InvalidOperationException(
                    $"Tồn kho món #{line.ProductID} vừa thay đổi. Vui lòng kiểm tra lại giỏ hàng.");
            }
        }

        var order = new Order
        {
            CustomerID = customer.CustomerID,
            EmployeeID = employeeId,
            PromotionID = promotionId,
            VoucherID = voucherId,
            OrderDate = DateTime.Now,
            TotalAmount = totalAmount,
            DiscountAmount = discountAmount,
            FinalAmount = finalAmount,
            PaymentMethod = paymentMethod,
            PaymentStatus = PaymentStatus.Paid,
            Status = OrderStatus.Completed,
            ReceiverName = selectedCustomer?.FullName ?? "Khách vãng lai",
            ReceiverPhone = selectedCustomer?.Phone,
            ShippingAddress = "Nhận tại quầy BakerySystem",
            Note = selectedCustomer != null
                ? $"Bán cho thành viên: {selectedCustomer.FullName}"
                : "Khách vãng lai mua lẻ tại quầy"
        };

        foreach (var line in lines)
        {
            order.OrderDetails.Add(new OrderDetail
            {
                ProductID = line.ProductID,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                DiscountAmount = 0,
                SubTotal = line.SubTotal
            });
            stockById[line.ProductID].Quantity -= line.Quantity;
        }

        if (voucherId.HasValue)
        {
            var voucher = await db.PromotionVouchers.FirstOrDefaultAsync(v => v.VoucherID == voucherId.Value, ct);
            if (voucher != null)
            {
                var activeUsedCount = await db.Orders.CountAsync(
                    o => o.VoucherID == voucherId.Value
                        && o.Status != OrderStatus.Cancelled, ct);
                if (voucher.UsageLimit.HasValue && activeUsedCount >= voucher.UsageLimit.Value)
                {
                    throw new InvalidOperationException($"Mã voucher '{voucher.VoucherCode}' đã đạt giới hạn lượt sử dụng.");
                }
                voucher.UsedCount = activeUsedCount + 1;
            }
        }

        if (promotionId.HasValue)
        {
            var invoice = await db.PromotionInvoices.FirstOrDefaultAsync(pi => pi.PromotionID == promotionId.Value, ct);
            if (invoice != null)
            {
                var activeUsedCount = await db.Orders.CountAsync(
                    o => o.PromotionID == promotionId.Value
                        && o.Status != OrderStatus.Cancelled, ct);
                if (invoice.UsageLimit.HasValue && activeUsedCount >= invoice.UsageLimit.Value)
                {
                    throw new InvalidOperationException("Mã khuyến mãi đã đạt giới hạn lượt sử dụng.");
                }
                invoice.UsedCount = activeUsedCount + 1;
            }
        }

        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        return order;
    }
}
