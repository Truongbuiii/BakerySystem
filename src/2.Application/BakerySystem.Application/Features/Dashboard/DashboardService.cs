using BakerySystem.Application.Common.Interfaces;
using BakerySystem.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BakerySystem.Application.Features.Dashboard;

public interface IDashboardService
{
    Task<DashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken = default);
}

public class DashboardService : IDashboardService
{
    private readonly IBakeryDbContext _context;

    public DashboardService(IBakeryDbContext context)
    {
        _context = context;
    }

    public async Task<DashboardStatsDto> GetDashboardStatsAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTime.Now;
        var today = now.Date;
        var tomorrow = today.AddDays(1);
        var yesterday = today.AddDays(-1);
        var sevenDaysAgo = today.AddDays(-6);
        var monthStart = new DateTime(now.Year, now.Month, 1);

        // 1. Operational Order Queue Counts (Real statuses used in BakerySystem)
        var pendingOrdersCount = await _context.Orders
            .AsNoTracking()
            .CountAsync(o => o.Status == OrderStatus.Pending, cancellationToken);

        var confirmedOrdersCount = await _context.Orders
            .AsNoTracking()
            .CountAsync(o => o.Status == OrderStatus.Confirmed || o.Status == OrderStatus.InProgress, cancellationToken);

        var deliveredOrdersCount = await _context.Orders
            .AsNoTracking()
            .CountAsync(o => o.Status == OrderStatus.Delivered || o.Status == OrderStatus.Shipping, cancellationToken);

        // 2. Actionable Orders Queue (Pending -> Confirmed -> Delivered)
        var actionableOrdersRaw = await _context.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.OrderDetails)
                .ThenInclude(d => d.Product)
            .Where(o => o.Status == OrderStatus.Pending
                     || o.Status == OrderStatus.Confirmed
                     || o.Status == OrderStatus.InProgress
                     || o.Status == OrderStatus.Delivered
                     || o.Status == OrderStatus.Shipping)
            .OrderByDescending(o => o.OrderDate)
            .Take(20)
            .ToListAsync(cancellationToken);

        var actionableOrders = actionableOrdersRaw
            .OrderBy(o => o.Status switch
            {
                OrderStatus.Pending => 0,
                OrderStatus.Confirmed or OrderStatus.InProgress => 1,
                _ => 2
            })
            .ThenByDescending(o => o.OrderDate)
            .Take(8)
            .Select(o =>
            {
                var items = o.OrderDetails?.ToList() ?? [];
                var summary = string.Join(", ", items
                    .Where(d => d.Product != null)
                    .Select(d => $"{d.Product!.ProductName} ×{d.Quantity}"));
                return new DashboardOrderAlertDto
                {
                    OrderID = o.OrderID,
                    OrderDate = o.OrderDate,
                    CustomerName = !string.IsNullOrWhiteSpace(o.ReceiverName)
                        ? o.ReceiverName
                        : (!string.IsNullOrWhiteSpace(o.Customer?.FullName) ? o.Customer.FullName : "Khách lẻ"),
                    ItemCount = items.Sum(d => d.Quantity),
                    ItemsSummary = string.IsNullOrWhiteSpace(summary) ? $"{items.Sum(d => d.Quantity)} món" : summary,
                    FinalAmount = o.FinalAmount,
                    Status = o.Status,
                    PaymentMethod = o.PaymentMethod,
                    PaymentStatus = o.PaymentStatus,
                    IsOnline = IsOnlineOrder(o.ShippingAddress)
                };
            })
            .ToList();

        // 3. Today, Yesterday, Month & Last 7 Days Revenue (Real Completed Orders)
        var todayOrders = await _context.Orders
            .AsNoTracking()
            .Where(o => o.OrderDate >= today && o.OrderDate < tomorrow)
            .Select(o => new { o.Status, o.FinalAmount, o.ShippingAddress })
            .ToListAsync(cancellationToken);

        var todayCompleted = todayOrders.Where(o => o.Status == OrderStatus.Completed).ToList();
        var todayRevenue = todayCompleted.Sum(o => o.FinalAmount);
        var todayPosCompleted = todayCompleted.Where(o => !IsOnlineOrder(o.ShippingAddress)).ToList();
        var todayOnlineCompleted = todayCompleted.Where(o => IsOnlineOrder(o.ShippingAddress)).ToList();

        var yesterdayRevenue = await _context.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.Completed && o.OrderDate >= yesterday && o.OrderDate < today)
            .SumAsync(o => (decimal?)o.FinalAmount, cancellationToken) ?? 0m;

        double? todayGrowth = null;
        if (yesterdayRevenue > 0m)
        {
            todayGrowth = Math.Round((double)((todayRevenue - yesterdayRevenue) / yesterdayRevenue * 100m), 1);
        }
        else if (todayRevenue > 0m)
        {
            todayGrowth = 100.0;
        }

        var monthRevenue = await _context.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.Completed && o.OrderDate >= monthStart && o.OrderDate < tomorrow)
            .SumAsync(o => (decimal?)o.FinalAmount, cancellationToken) ?? 0m;

        var last7Orders = await _context.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.Completed && o.OrderDate >= sevenDaysAgo && o.OrderDate < tomorrow)
            .Select(o => new { o.OrderDate, o.FinalAmount })
            .ToListAsync(cancellationToken);

        var last7DaysTrend = Enumerable.Range(0, 7)
            .Select(offset =>
            {
                var d = sevenDaysAgo.AddDays(offset);
                var matched = last7Orders.Where(o => o.OrderDate.Date == d).ToList();
                return new DashboardDailyTrendDto
                {
                    Date = d,
                    Label = d.ToString("dd/MM"),
                    Revenue = matched.Sum(o => o.FinalAmount),
                    OrderCount = matched.Count
                };
            })
            .ToList();

        var sixMonthsStart = new DateTime(now.Year, now.Month, 1).AddMonths(-5);
        var last6MonthOrders = await _context.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.Completed && o.OrderDate >= sixMonthsStart && o.OrderDate < tomorrow)
            .Select(o => new { o.OrderDate, o.FinalAmount })
            .ToListAsync(cancellationToken);

        var last6MonthsTrend = Enumerable.Range(0, 6)
            .Select(offset =>
            {
                var m = sixMonthsStart.AddMonths(offset);
                var matched = last6MonthOrders
                    .Where(o => o.OrderDate.Year == m.Year && o.OrderDate.Month == m.Month)
                    .ToList();
                return new DashboardDailyTrendDto
                {
                    Date = m,
                    Label = $"T{m.Month}/{m.Year % 100:D2}",
                    Revenue = matched.Sum(o => o.FinalAmount),
                    OrderCount = matched.Count
                };
            })
            .ToList();

        // 4. Inventory & Catalog Health
        var activeProducts = await _context.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Where(p => p.IsActive)
            .ToListAsync(cancellationToken);

        var activeCategoriesCount = await _context.Categories
            .AsNoTracking()
            .Where(c => c.IsActive)
            .CountAsync(cancellationToken);

        var lowStockAlerts = activeProducts
            .Where(p => p.Quantity <= 10)
            .OrderBy(p => p.Quantity)
            .ThenBy(p => p.ProductName)
            .Take(8)
            .Select(p => new DashboardLowStockDto
            {
                ProductID = p.ProductID,
                ProductName = p.ProductName,
                CategoryName = p.Category?.CategoryName ?? "Khác",
                Quantity = p.Quantity,
                Price = p.Price
            })
            .ToList();

        var pendingImportsCount = await _context.ImportReceipts
            .AsNoTracking()
            .CountAsync(i => i.Status == ImportReceiptStatus.Pending, cancellationToken);

        // 5. Customers & Active Promotions
        var totalCustomersCount = await _context.Customers
            .AsNoTracking()
            .CountAsync(cancellationToken);

        var activeCustomersThisMonth = await _context.Orders
            .AsNoTracking()
            .Where(o => o.OrderDate >= monthStart && o.Status != OrderStatus.Cancelled)
            .Select(o => o.CustomerID)
            .Distinct()
            .CountAsync(cancellationToken);

        var activePromotionsRaw = await _context.Promotions
            .AsNoTracking()
            .Where(p => p.Status == "Active" && p.StartDate <= now && p.EndDate >= now)
            .OrderBy(p => p.EndDate)
            .Take(5)
            .ToListAsync(cancellationToken);

        var activePromotions = activePromotionsRaw
            .Select(p => new DashboardPromotionDto
            {
                PromotionID = p.PromotionID,
                PromotionCode = p.PromotionCode,
                PromotionName = p.PromotionName,
                PromotionType = p.PromotionType,
                EndDate = p.EndDate,
                DaysRemaining = Math.Max(0, (int)Math.Ceiling((p.EndDate.Date - today).TotalDays))
            })
            .ToList();

        // 6. Recent Import Receipts
        var recentImportsRaw = await _context.ImportReceipts
            .AsNoTracking()
            .Include(i => i.Supplier)
            .OrderByDescending(i => i.ReceiptDate)
            .Take(4)
            .ToListAsync(cancellationToken);

        var recentImports = recentImportsRaw
            .Select(i => new DashboardImportDto
            {
                ReceiptID = i.ReceiptID,
                ReceiptDate = i.ReceiptDate,
                SupplierName = i.Supplier?.SupplierName ?? $"NCC #{i.SupplierID}",
                TotalAmount = i.TotalAmount,
                Status = i.Status
            })
            .ToList();

        // 7. Top Selling Products (Completed orders only — 100% Real)
        var topProductGroups = await _context.OrderDetails
            .AsNoTracking()
            .Where(od => od.Order.Status == OrderStatus.Completed)
            .GroupBy(od => new
            {
                od.ProductID,
                od.Product.ProductName,
                CategoryName = od.Product.Category.CategoryName,
                CurrentStock = od.Product.Quantity
            })
            .Select(g => new
            {
                g.Key.ProductID,
                g.Key.ProductName,
                g.Key.CategoryName,
                g.Key.CurrentStock,
                QuantitySold = g.Sum(x => x.Quantity),
                TotalRevenue = g.Sum(x => x.SubTotal)
            })
            .OrderByDescending(x => x.TotalRevenue)
            .ThenByDescending(x => x.QuantitySold)
            .Take(5)
            .ToListAsync(cancellationToken);

        var topSellingProducts = topProductGroups
            .Select((p, idx) => new TopSellingProductDto
            {
                Rank = idx + 1,
                ProductID = p.ProductID,
                ProductName = p.ProductName,
                CategoryName = p.CategoryName,
                CurrentStock = p.CurrentStock,
                QuantitySold = p.QuantitySold,
                TotalRevenue = p.TotalRevenue,
                LevelBadge = idx == 0 ? "Top 1 bán chạy" : (idx <= 2 ? "Chủ lực" : "Ổn định")
            })
            .ToList();

        // 8. Real-time System Timeline (Merged latest Orders & Import Receipts)
        var latestOrders = await _context.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .OrderByDescending(o => o.OrderDate)
            .Take(5)
            .ToListAsync(cancellationToken);

        var activities = new List<RecentActivityDto>();
        foreach (var order in latestOrders)
        {
            var color = order.Status switch
            {
                OrderStatus.Completed => "success",
                OrderStatus.Delivered or OrderStatus.Shipping => "primary",
                OrderStatus.Confirmed => "secondary",
                OrderStatus.Cancelled => "error",
                _ => "warning"
            };

            var title = order.Status switch
            {
                OrderStatus.Completed => $"Hoàn tất đơn #HD-{order.OrderID:D4}",
                OrderStatus.Delivered or OrderStatus.Shipping => $"Đang giao đơn #HD-{order.OrderID:D4}",
                OrderStatus.Confirmed => $"Đã duyệt đơn #HD-{order.OrderID:D4}",
                OrderStatus.Cancelled => $"Đã hủy đơn #HD-{order.OrderID:D4}",
                _ => $"Đơn mới chờ duyệt #HD-{order.OrderID:D4}"
            };

            var cust = !string.IsNullOrWhiteSpace(order.ReceiverName)
                ? order.ReceiverName
                : (!string.IsNullOrWhiteSpace(order.Customer?.FullName) ? order.Customer.FullName : "Khách lẻ");

            activities.Add(new RecentActivityDto
            {
                Timestamp = order.OrderDate,
                TimeText = FormatRelativeTime(order.OrderDate, today),
                Title = title,
                Detail = $"{cust} · {order.FinalAmount:N0} đ ({order.PaymentMethod})",
                ColorType = color,
                LinkUrl = $"/orders?order={order.OrderID}"
            });
        }

        foreach (var imp in recentImports.Take(2))
        {
            activities.Add(new RecentActivityDto
            {
                Timestamp = imp.ReceiptDate,
                TimeText = FormatRelativeTime(imp.ReceiptDate, today),
                Title = $"Phiếu nhập kho #PN-{imp.ReceiptID:D4}",
                Detail = $"{imp.SupplierName} · {imp.TotalAmount:N0} đ",
                ColorType = imp.Status == ImportReceiptStatus.Completed ? "secondary" : "warning",
                LinkUrl = "/import-receipt-management"
            });
        }

        var recentActivities = activities
            .OrderByDescending(a => a.Timestamp)
            .Take(6)
            .ToList();

        return new DashboardStatsDto
        {
            PendingOrdersCount = pendingOrdersCount,
            ConfirmedOrdersCount = confirmedOrdersCount,
            DeliveredOrdersCount = deliveredOrdersCount,
            TodayRevenue = todayRevenue,
            YesterdayRevenue = yesterdayRevenue,
            TodayRevenueGrowthPercent = todayGrowth,
            TodayOrdersCount = todayOrders.Count,
            TodayCompletedOrdersCount = todayCompleted.Count,
            TodayPosRevenue = todayPosCompleted.Sum(o => o.FinalAmount),
            TodayOnlineRevenue = todayOnlineCompleted.Sum(o => o.FinalAmount),
            TodayPosOrdersCount = todayPosCompleted.Count,
            TodayOnlineOrdersCount = todayOnlineCompleted.Count,
            MonthRevenue = monthRevenue,
            Last7DaysRevenue = last7DaysTrend.Sum(x => x.Revenue),
            Last6MonthsRevenue = last6MonthsTrend.Sum(x => x.Revenue),
            TotalProductsCount = activeProducts.Count,
            ActiveCategoriesCount = activeCategoriesCount,
            TotalStockUnits = activeProducts.Sum(p => p.Quantity),
            OutOfStockProductsCount = activeProducts.Count(p => p.Quantity <= 0),
            LowStockProductsCount = activeProducts.Count(p => p.Quantity > 0 && p.Quantity <= 10),
            PendingImportReceiptsCount = pendingImportsCount,
            TotalCustomersCount = totalCustomersCount,
            ActiveCustomersThisMonthCount = activeCustomersThisMonth,
            ActivePromotionsCount = activePromotions.Count,
            ActionableOrders = actionableOrders,
            LowStockAlerts = lowStockAlerts,
            Last7DaysTrend = last7DaysTrend,
            Last6MonthsTrend = last6MonthsTrend,
            ActivePromotions = activePromotions,
            RecentImports = recentImports,
            TopSellingProducts = topSellingProducts,
            RecentActivities = recentActivities
        };
    }

    private static bool IsOnlineOrder(string? shippingAddress) =>
        !string.IsNullOrWhiteSpace(shippingAddress) &&
        !shippingAddress.Contains("Nhận tại quầy", StringComparison.OrdinalIgnoreCase) &&
        !shippingAddress.Contains("Mua trực tiếp tại", StringComparison.OrdinalIgnoreCase);

    private static string FormatRelativeTime(DateTime timestamp, DateTime today) =>
        timestamp.Date == today
            ? timestamp.ToString("HH:mm")
            : timestamp.ToString("dd/MM HH:mm");
}
