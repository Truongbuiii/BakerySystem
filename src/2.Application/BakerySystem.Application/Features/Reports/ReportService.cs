using BakerySystem.Application.Common.Interfaces;
using BakerySystem.Domain.Entities;
using BakerySystem.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BakerySystem.Application.Features.Reports;

public sealed class ReportService(IBakeryDbContext db)
{
    private static readonly string[] CategoryPalette =
        ["#2563eb", "#10b981", "#f59e0b", "#8b5cf6", "#ec4899", "#06b6d4", "#f97316"];

    public async Task<ReportAnalyticsResult> GetReportAnalyticsAsync(
        ReportAnalyticsRequest request,
        CancellationToken ct = default)
    {
        // 1. Truy vấn đơn hàng trong kỳ
        var ordersQuery = db.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.OrderDetails)
                .ThenInclude(d => d.Product)
                    .ThenInclude(p => p.Category)
            .AsQueryable();

        var importsQuery = db.ImportReceipts
            .AsNoTracking()
            .Where(i => i.Status == ImportReceiptStatus.Completed);

        if (request.StartDate.HasValue && request.EndDate.HasValue)
        {
            var start = request.StartDate.Value;
            var end = request.EndDate.Value;
            ordersQuery = ordersQuery.Where(o => o.OrderDate >= start && o.OrderDate <= end);
            importsQuery = importsQuery.Where(i => i.ReceiptDate >= start && i.ReceiptDate <= end);
        }

        var orders = await ordersQuery.OrderByDescending(o => o.OrderDate).ToListAsync(ct);
        var importCashflow = await importsQuery.SumAsync(i => i.TotalAmount, ct);

        var activeProducts = await db.Products
            .AsNoTracking()
            .Include(p => p.Category)
            .Where(p => p.IsActive)
            .OrderBy(p => p.ProductName)
            .ToListAsync(ct);

        // 2. Tính giá vốn bình quân & map danh sách đơn hàng
        var unitCostMap = await BuildProductUnitCostMapAsync(request.EndDate, ct);
        var orderItems = orders.Select(o => MapOrderItem(o, unitCostMap)).ToList();
        var completedOrders = orderItems.Where(o => o.Status == OrderStatus.Completed).ToList();

        var actualRevenue = completedOrders.Sum(o => o.FinalAmount);
        var totalCogs = completedOrders.Sum(o => o.CostOfGoodsSold);

        // 3. So sánh doanh thu kỳ trước (nếu có)
        var hasComparison = request.PreviousStartDate.HasValue && request.PreviousEndDate.HasValue;
        decimal prevRevenue = 0m;
        if (hasComparison)
        {
            var prevStart = request.PreviousStartDate!.Value;
            var prevEnd = request.PreviousEndDate!.Value;
            prevRevenue = await db.Orders
                .AsNoTracking()
                .Where(o => o.Status == OrderStatus.Completed && o.OrderDate >= prevStart && o.OrderDate <= prevEnd)
                .SumAsync(o => o.FinalAmount, ct);
        }

        var kpi = new ReportKpiSummary
        {
            ActualRevenue = actualRevenue,
            CostOfGoodsSold = totalCogs,
            TotalOrdersCount = orderItems.Count,
            CompletedOrdersCount = completedOrders.Count,
            PeriodImportCashflow = importCashflow,
            HasComparison = hasComparison,
            PreviousRevenue = prevRevenue,
            RevenueGrowthPercent = hasComparison ? ComputeGrowthPercent(actualRevenue, prevRevenue) : null
        };

        var inventory = new ReportInventorySummary
        {
            TotalStockUnits = activeProducts.Sum(p => p.Quantity),
            LowStockCount = activeProducts.Count(p => p.Quantity <= 10)
        };

        // 4. Thống kê 4 Quý (Q1..Q4) theo năm tham chiếu
        var analyticsYear = request.ReferenceYear > 0 ? request.ReferenceYear : DateTime.Now.Year;
        var yearStart = new DateTime(analyticsYear, 1, 1);
        var yearEnd = new DateTime(analyticsYear, 12, 31).AddDays(1).AddTicks(-1);

        var yearOrdersRaw = await db.Orders
            .AsNoTracking()
            .Include(o => o.Customer)
            .Include(o => o.OrderDetails)
                .ThenInclude(d => d.Product)
                    .ThenInclude(p => p.Category)
            .Where(o => o.Status == OrderStatus.Completed && o.OrderDate >= yearStart && o.OrderDate <= yearEnd)
            .ToListAsync(ct);

        var yearCompletedOrders = yearOrdersRaw.Select(o => MapOrderItem(o, unitCostMap)).ToList();
        var (yearQuarters, productQuarterlyMap, categoryQuarterlyMap, topProductsByQuarter) =
            BuildAnnualQuarterlyAnalytics(yearCompletedOrders, activeProducts, unitCostMap);

        return new ReportAnalyticsResult
        {
            AnalyticsYear = analyticsYear,
            Kpi = kpi,
            Inventory = inventory,
            YearQuarters = yearQuarters,
            TopProductsByQuarter = topProductsByQuarter,
            Channels = BuildChannelBreakdown(completedOrders, actualRevenue),
            Payments = BuildPaymentBreakdown(completedOrders, actualRevenue),
            Categories = BuildCategoryBreakdown(completedOrders, actualRevenue, categoryQuarterlyMap),
            Products = BuildProductPerformance(activeProducts, completedOrders, unitCostMap, productQuarterlyMap),
            TopCustomers = BuildTopCustomers(completedOrders),
            Orders = orderItems
        };
    }

    private async Task<Dictionary<int, decimal>> BuildProductUnitCostMapAsync(DateTime? asOfEndDate, CancellationToken ct)
    {
        var query = db.ImportReceiptDetails
            .AsNoTracking()
            .Where(d => d.ImportReceipt.Status == ImportReceiptStatus.Completed);

        if (asOfEndDate.HasValue)
        {
            var end = asOfEndDate.Value;
            query = query.Where(d => d.ImportReceipt.ReceiptDate <= end);
        }

        // Giá vốn bình quân gia quyền từ phiếu nhập hoàn tất
        var importStats = await query
            .GroupBy(d => d.ProductID)
            .Select(g => new
            {
                ProductID = g.Key,
                TotalQty = g.Sum(x => x.Quantity),
                TotalSubTotal = g.Sum(x => x.SubTotal),
                AvgUnitPrice = g.Average(x => x.UnitPrice)
            })
            .ToListAsync(ct);

        var costMap = new Dictionary<int, decimal>();
        foreach (var s in importStats)
        {
            if (s.TotalQty > 0 && s.TotalSubTotal > 0)
                costMap[s.ProductID] = s.TotalSubTotal / s.TotalQty;
            else if (s.AvgUnitPrice > 0)
                costMap[s.ProductID] = s.AvgUnitPrice;
        }

        // Dự phòng: lấy giá nhập trung bình từ bảng SupplierProducts
        var supplierPrices = await db.SupplierProducts
            .AsNoTracking()
            .Where(sp => sp.PurchasePrice > 0)
            .GroupBy(sp => sp.ProductID)
            .Select(g => new { ProductID = g.Key, AvgPrice = g.Average(x => x.PurchasePrice) })
            .ToListAsync(ct);

        foreach (var sp in supplierPrices)
        {
            costMap.TryAdd(sp.ProductID, sp.AvgPrice);
        }

        return costMap;
    }

    private static ReportOrderItem MapOrderItem(Order order, Dictionary<int, decimal> unitCostMap)
    {
        var isOnline = IsOnlineOrder(order.ShippingAddress);
        var customerName = !string.IsNullOrWhiteSpace(order.Customer?.FullName)
            ? order.Customer!.FullName
            : !string.IsNullOrWhiteSpace(order.ReceiverName) ? order.ReceiverName : "Khách lẻ";
        var customerPhone = !string.IsNullOrWhiteSpace(order.Customer?.Phone)
            ? order.Customer!.Phone
            : order.ReceiverPhone;

        var ratio = order.TotalAmount > 0 ? order.FinalAmount / order.TotalAmount : 1m;
        var details = order.OrderDetails.ToList();
        var lines = new List<ReportOrderLineItem>(details.Count);
        decimal allocatedRunning = 0m;

        for (var i = 0; i < details.Count; i++)
        {
            var d = details[i];
            var unitCost = unitCostMap.GetValueOrDefault(d.ProductID);

            // Phân bổ giảm giá hóa đơn theo tỷ lệ để tổng các dòng khớp FinalAmount
            decimal allocatedNet;
            if (i == details.Count - 1 && order.TotalAmount > 0)
            {
                allocatedNet = order.FinalAmount - allocatedRunning;
            }
            else
            {
                allocatedNet = Math.Round(d.SubTotal * ratio, 2, MidpointRounding.AwayFromZero);
                allocatedRunning += allocatedNet;
            }

            lines.Add(new ReportOrderLineItem
            {
                ProductID = d.ProductID,
                CategoryID = d.Product?.CategoryID ?? 0,
                ProductName = d.Product?.ProductName ?? $"Sản phẩm #{d.ProductID}",
                CategoryName = d.Product?.Category?.CategoryName ?? "Khác",
                Quantity = d.Quantity,
                UnitPrice = d.UnitPrice,
                AllocatedNetRevenue = allocatedNet,
                LineCost = d.Quantity * unitCost
            });
        }

        return new ReportOrderItem
        {
            OrderID = order.OrderID,
            CustomerID = order.CustomerID,
            OrderDate = order.OrderDate,
            CustomerName = customerName,
            CustomerPhone = customerPhone,
            ChannelKey = isOnline ? "online" : "pos",
            ChannelLabel = isOnline ? "Đặt Online" : "Tại quầy POS",
            PaymentGroupKey = ResolvePaymentGroupKey(order.PaymentMethod),
            PaymentMethodLabel = GetPaymentMethodLabel(order.PaymentMethod),
            Status = order.Status,
            FinalAmount = order.FinalAmount,
            CostOfGoodsSold = lines.Sum(l => l.LineCost),
            Lines = lines
        };
    }

    private static (
        List<ReportQuarterMetric> YearQuarters,
        Dictionary<int, List<ReportQuarterMetric>> ProductQuarterlyMap,
        Dictionary<int, List<ReportQuarterMetric>> CategoryQuarterlyMap,
        Dictionary<int, List<ReportProductItem>> TopProductsByQuarter)
        BuildAnnualQuarterlyAnalytics(
            List<ReportOrderItem> yearCompletedOrders,
            List<Product> activeProducts,
            Dictionary<int, decimal> unitCostMap)
    {
        static int GetQuarter(DateTime dt) => (dt.Month - 1) / 3 + 1;

        var yearQuarters = Enumerable.Range(1, 4).Select(q =>
        {
            var qOrders = yearCompletedOrders.Where(o => GetQuarter(o.OrderDate) == q).ToList();
            return new ReportQuarterMetric
            {
                Quarter = q,
                OrderCount = qOrders.Count,
                SoldQuantity = qOrders.Sum(o => o.Lines.Sum(l => l.Quantity)),
                NetRevenue = qOrders.Sum(o => o.FinalAmount),
                CostOfGoodsSold = qOrders.Sum(o => o.CostOfGoodsSold)
            };
        }).ToList();

        var linesWithQuarter = yearCompletedOrders
            .SelectMany(o => o.Lines.Select(l => (o.OrderID, Quarter: GetQuarter(o.OrderDate), Line: l)))
            .ToList();

        var productQuarterlyMap = GroupQuarterlyMetrics(linesWithQuarter, x => x.Line.ProductID);
        var categoryQuarterlyMap = GroupQuarterlyMetrics(linesWithQuarter, x => x.Line.CategoryID);

        var topProductsByQuarter = Enumerable.Range(1, 4).ToDictionary(
            q => q,
            q =>
            {
                var qOrders = yearCompletedOrders.Where(o => GetQuarter(o.OrderDate) == q).ToList();
                return BuildProductPerformance(activeProducts, qOrders, unitCostMap, productQuarterlyMap)
                    .Where(p => p.SoldQuantity > 0)
                    .OrderByDescending(p => p.NetRevenue)
                    .ThenByDescending(p => p.SoldQuantity)
                    .ToList();
            });

        return (yearQuarters, productQuarterlyMap, categoryQuarterlyMap, topProductsByQuarter);
    }

    private static Dictionary<int, List<ReportQuarterMetric>> GroupQuarterlyMetrics(
        List<(int OrderID, int Quarter, ReportOrderLineItem Line)> lines,
        Func<(int OrderID, int Quarter, ReportOrderLineItem Line), int> keySelector) =>
        lines.GroupBy(keySelector).ToDictionary(
            g => g.Key,
            g => Enumerable.Range(1, 4).Select(q =>
            {
                var qLines = g.Where(x => x.Quarter == q).ToList();
                return new ReportQuarterMetric
                {
                    Quarter = q,
                    OrderCount = qLines.Select(x => x.OrderID).Distinct().Count(),
                    SoldQuantity = qLines.Sum(x => x.Line.Quantity),
                    NetRevenue = qLines.Sum(x => x.Line.AllocatedNetRevenue),
                    CostOfGoodsSold = qLines.Sum(x => x.Line.LineCost)
                };
            }).ToList());

    private static List<ReportQuarterMetric> CreateEmptyQuarters() =>
        Enumerable.Range(1, 4).Select(q => new ReportQuarterMetric { Quarter = q }).ToList();

    private static List<ReportChannelItem> BuildChannelBreakdown(List<ReportOrderItem> completedOrders, decimal totalRevenue)
    {
        var specs = new[]
        {
            (Key: "pos", Label: "Bán tại quầy (POS)", Icon: "solar:shop-2-bold"),
            (Key: "online", Label: "Đặt Online (Web / Giao hàng)", Icon: "solar:bag-smile-bold")
        };

        return specs.Select(s =>
        {
            var matched = completedOrders.Where(o => o.ChannelKey == s.Key).ToList();
            var rev = matched.Sum(o => o.FinalAmount);
            return new ReportChannelItem
            {
                ChannelKey = s.Key,
                DisplayName = s.Label,
                OrderCount = matched.Count,
                Revenue = rev,
                CostOfGoodsSold = matched.Sum(o => o.CostOfGoodsSold),
                Percentage = totalRevenue > 0 ? rev / totalRevenue * 100m : 0m,
                Icon = s.Icon
            };
        }).ToList();
    }

    private static List<ReportPaymentItem> BuildPaymentBreakdown(List<ReportOrderItem> completedOrders, decimal totalRevenue)
    {
        var specs = new[]
        {
            (Key: "cod_cash", Label: "Tiền mặt / COD", Icon: "solar:wallet-money-bold", AlwaysShow: true),
            (Key: "bank_transfer", Label: "Chuyển khoản / VietQR", Icon: "solar:card-transfer-bold", AlwaysShow: true),
            (Key: "vnpay", Label: "VNPAY", Icon: "solar:qr-code-bold", AlwaysShow: false),
            (Key: "momo", Label: "Ví MoMo", Icon: "solar:smartphone-2-bold", AlwaysShow: false),
            (Key: "other", Label: "Phương thức khác", Icon: "solar:card-bold", AlwaysShow: false)
        };

        return specs
            .Select(s => (Spec: s, Matched: completedOrders.Where(o => o.PaymentGroupKey == s.Key).ToList()))
            .Where(x => x.Spec.AlwaysShow || x.Matched.Count > 0)
            .Select(x =>
            {
                var amount = x.Matched.Sum(o => o.FinalAmount);
                return new ReportPaymentItem
                {
                    DisplayName = x.Spec.Label,
                    OrderCount = x.Matched.Count,
                    Amount = amount,
                    Percentage = totalRevenue > 0 ? amount / totalRevenue * 100m : 0m,
                    Icon = x.Spec.Icon
                };
            })
            .ToList();
    }

    private static List<ReportCategoryItem> BuildCategoryBreakdown(
        List<ReportOrderItem> completedOrders,
        decimal totalRevenue,
        Dictionary<int, List<ReportQuarterMetric>> categoryQuarterlyMap) =>
        completedOrders
            .SelectMany(o => o.Lines)
            .GroupBy(l => new { l.CategoryID, l.CategoryName })
            .Select(g => new
            {
                g.Key.CategoryID,
                g.Key.CategoryName,
                ProductCount = g.Select(x => x.ProductID).Distinct().Count(),
                SoldQuantity = g.Sum(x => x.Quantity),
                Revenue = g.Sum(x => x.AllocatedNetRevenue),
                Cogs = g.Sum(x => x.LineCost)
            })
            .OrderByDescending(c => c.Revenue)
            .Select((c, idx) => new ReportCategoryItem
            {
                CategoryID = c.CategoryID,
                CategoryName = c.CategoryName,
                ProductCount = c.ProductCount,
                SoldQuantity = c.SoldQuantity,
                Revenue = c.Revenue,
                CostOfGoodsSold = c.Cogs,
                Percentage = totalRevenue > 0 ? c.Revenue / totalRevenue * 100m : 0m,
                ColorHex = CategoryPalette[idx % CategoryPalette.Length],
                QuarterlyMetrics = categoryQuarterlyMap.GetValueOrDefault(c.CategoryID) ?? CreateEmptyQuarters()
            })
            .ToList();

    private static List<ReportProductItem> BuildProductPerformance(
        List<Product> activeProducts,
        List<ReportOrderItem> completedOrders,
        Dictionary<int, decimal> unitCostMap,
        Dictionary<int, List<ReportQuarterMetric>> productQuarterlyMap)
    {
        var salesByProduct = completedOrders
            .SelectMany(o => o.Lines.Select(l => (o.OrderID, Line: l)))
            .GroupBy(x => x.Line.ProductID)
            .ToDictionary(
                g => g.Key,
                g => (
                    First: g.First().Line,
                    SoldQuantity: g.Sum(x => x.Line.Quantity),
                    OrderCount: g.Select(x => x.OrderID).Distinct().Count(),
                    NetRevenue: g.Sum(x => x.Line.AllocatedNetRevenue),
                    TotalCost: g.Sum(x => x.Line.LineCost)
                ));

        var activeMap = activeProducts.ToDictionary(p => p.ProductID);
        var allProductIds = activeMap.Keys.Union(salesByProduct.Keys);

        return allProductIds
            .Select(id =>
            {
                activeMap.TryGetValue(id, out var product);
                var hasSale = salesByProduct.TryGetValue(id, out var sale);
                var hasCost = unitCostMap.TryGetValue(id, out var unitCost);

                return new ReportProductItem
                {
                    ProductID = id,
                    CategoryID = product?.CategoryID ?? sale.First.CategoryID,
                    ProductName = product?.ProductName ?? sale.First.ProductName,
                    CategoryName = product?.Category?.CategoryName ?? (hasSale ? sale.First.CategoryName : "Khác"),
                    RetailPrice = product?.Price ?? sale.First.UnitPrice,
                    UnitCost = hasCost ? unitCost : 0m,
                    HasUnitCost = hasCost,
                    CurrentStock = product?.Quantity ?? 0,
                    SoldQuantity = hasSale ? sale.SoldQuantity : 0,
                    OrderCount = hasSale ? sale.OrderCount : 0,
                    NetRevenue = hasSale ? sale.NetRevenue : 0m,
                    TotalCost = hasSale ? sale.TotalCost : 0m,
                    QuarterlyMetrics = productQuarterlyMap.GetValueOrDefault(id) ?? CreateEmptyQuarters()
                };
            })
            .OrderByDescending(p => p.SoldQuantity)
            .ThenByDescending(p => p.NetRevenue)
            .ToList();
    }

    private static List<ReportCustomerItem> BuildTopCustomers(List<ReportOrderItem> completedOrders) =>
        completedOrders
            .GroupBy(o => o.CustomerID)
            .Select(g =>
            {
                var latest = g.OrderByDescending(x => x.OrderDate).First();
                return new ReportCustomerItem
                {
                    CustomerName = latest.CustomerName == "Khách lẻ" ? $"Khách hàng #{g.Key}" : latest.CustomerName,
                    Phone = latest.CustomerPhone,
                    CompletedOrderCount = g.Count(),
                    TotalSpent = g.Sum(x => x.FinalAmount)
                };
            })
            .OrderByDescending(c => c.TotalSpent)
            .ThenByDescending(c => c.CompletedOrderCount)
            .Take(8)
            .ToList();

    private static decimal? ComputeGrowthPercent(decimal current, decimal previous) =>
        previous == 0m
            ? (current == 0m ? 0m : null)
            : ((current - previous) / Math.Abs(previous)) * 100m;

    private static bool IsOnlineOrder(string? shippingAddress) =>
        !string.IsNullOrWhiteSpace(shippingAddress) &&
        !shippingAddress.Contains("Nhận tại quầy", StringComparison.OrdinalIgnoreCase) &&
        !shippingAddress.Contains("Mua trực tiếp tại", StringComparison.OrdinalIgnoreCase);

    private static string ResolvePaymentGroupKey(string? method)
    {
        if (string.Equals(method, "Cash", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(method, PaymentMethod.COD, StringComparison.OrdinalIgnoreCase))
            return "cod_cash";
        if (string.Equals(method, PaymentMethod.BankTransfer, StringComparison.OrdinalIgnoreCase))
            return "bank_transfer";
        if (string.Equals(method, PaymentMethod.VNPAY, StringComparison.OrdinalIgnoreCase))
            return "vnpay";
        if (string.Equals(method, PaymentMethod.MoMo, StringComparison.OrdinalIgnoreCase))
            return "momo";
        return "other";
    }

    private static string GetPaymentMethodLabel(string? method) => method switch
    {
        PaymentMethod.COD or "Cash" => "Tiền mặt / COD",
        PaymentMethod.BankTransfer => "Chuyển khoản / QR",
        PaymentMethod.VNPAY => "VNPAY",
        PaymentMethod.MoMo => "MoMo",
        _ => string.IsNullOrWhiteSpace(method) ? "Khác" : method
    };
}
