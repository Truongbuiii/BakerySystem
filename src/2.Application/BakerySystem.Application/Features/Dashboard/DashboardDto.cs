namespace BakerySystem.Application.Features.Dashboard;

public class DashboardStatsDto
{
    // 1. Operational Order Queue (Real-time)
    public int PendingOrdersCount { get; set; }
    public int ConfirmedOrdersCount { get; set; }
    public int DeliveredOrdersCount { get; set; }
    public int ActionRequiredOrdersCount => PendingOrdersCount + ConfirmedOrdersCount;

    // Backward-compatible aliases for Employee shift view
    public int BakingOrdersCount => PendingOrdersCount + ConfirmedOrdersCount;
    public int ShippingOrdersCount => DeliveredOrdersCount;

    // 2. Today & Period Revenue (100% Real DB)
    public decimal TodayRevenue { get; set; }
    public decimal YesterdayRevenue { get; set; }
    public double? TodayRevenueGrowthPercent { get; set; }
    public int TodayOrdersCount { get; set; }
    public int TodayCompletedOrdersCount { get; set; }
    public decimal TodayPosRevenue { get; set; }
    public decimal TodayOnlineRevenue { get; set; }
    public int TodayPosOrdersCount { get; set; }
    public int TodayOnlineOrdersCount { get; set; }
    public decimal MonthRevenue { get; set; }
    public decimal Last7DaysRevenue { get; set; }
    public decimal Last6MonthsRevenue { get; set; }

    // 3. Inventory & Catalog Health
    public int TotalProductsCount { get; set; }
    public int ActiveCategoriesCount { get; set; }
    public int TotalStockUnits { get; set; }
    public int OutOfStockProductsCount { get; set; }
    public int LowStockProductsCount { get; set; }
    public int PendingImportReceiptsCount { get; set; }

    // 4. Customers & Promotions
    public int TotalCustomersCount { get; set; }
    public int ActiveCustomersThisMonthCount { get; set; }
    public int ActivePromotionsCount { get; set; }

    // 5. Actionable Lists & Real Trend Data
    public List<DashboardOrderAlertDto> ActionableOrders { get; set; } = new();
    public List<DashboardLowStockDto> LowStockAlerts { get; set; } = new();
    public List<DashboardDailyTrendDto> Last7DaysTrend { get; set; } = new();
    public List<DashboardDailyTrendDto> Last6MonthsTrend { get; set; } = new();
    public List<DashboardPromotionDto> ActivePromotions { get; set; } = new();
    public List<DashboardImportDto> RecentImports { get; set; } = new();
    public List<TopSellingProductDto> TopSellingProducts { get; set; } = new();
    public List<RecentActivityDto> RecentActivities { get; set; } = new();
}

public class DashboardOrderAlertDto
{
    public int OrderID { get; set; }
    public DateTime OrderDate { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public int ItemCount { get; set; }
    public string ItemsSummary { get; set; } = string.Empty;
    public decimal FinalAmount { get; set; }
    public string Status { get; set; } = string.Empty;
    public string PaymentMethod { get; set; } = string.Empty;
    public string PaymentStatus { get; set; } = string.Empty;
    public bool IsOnline { get; set; }
}

public class DashboardLowStockDto
{
    public int ProductID { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal Price { get; set; }
}

public class DashboardDailyTrendDto
{
    public DateTime Date { get; set; }
    public string Label { get; set; } = string.Empty;
    public decimal Revenue { get; set; }
    public int OrderCount { get; set; }
}

public class DashboardPromotionDto
{
    public int PromotionID { get; set; }
    public string PromotionCode { get; set; } = string.Empty;
    public string PromotionName { get; set; } = string.Empty;
    public string PromotionType { get; set; } = string.Empty;
    public DateTime EndDate { get; set; }
    public int DaysRemaining { get; set; }
}

public class DashboardImportDto
{
    public int ReceiptID { get; set; }
    public DateTime ReceiptDate { get; set; }
    public string SupplierName { get; set; } = string.Empty;
    public decimal TotalAmount { get; set; }
    public string Status { get; set; } = string.Empty;
}

public class TopSellingProductDto
{
    public int Rank { get; set; }
    public int ProductID { get; set; }
    public string ProductName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public int CurrentStock { get; set; }
    public int QuantitySold { get; set; }
    public decimal TotalRevenue { get; set; }
    public string LevelBadge { get; set; } = "Bán chạy";
}

public class RecentActivityDto
{
    public DateTime Timestamp { get; set; }
    public string TimeText { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string ColorType { get; set; } = "primary"; // primary, secondary, success, warning, error
    public string? LinkUrl { get; set; }
}
