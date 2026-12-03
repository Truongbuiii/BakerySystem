using BakerySystem.Domain.Enums;

namespace BakerySystem.Application.Features.Reports;

public sealed class ReportAnalyticsRequest
{
    public DateTime? StartDate { get; init; }
    public DateTime? EndDate { get; init; }
    public DateTime? PreviousStartDate { get; init; }
    public DateTime? PreviousEndDate { get; init; }
    public int ReferenceYear { get; init; } = DateTime.Now.Year;
}

public sealed class ReportAnalyticsResult
{
    public int AnalyticsYear { get; init; } = DateTime.Now.Year;
    public ReportKpiSummary Kpi { get; init; } = new();
    public ReportInventorySummary Inventory { get; init; } = new();
    public List<ReportQuarterMetric> YearQuarters { get; init; } = [];
    public Dictionary<int, List<ReportProductItem>> TopProductsByQuarter { get; init; } = [];
    public List<ReportChannelItem> Channels { get; init; } = [];
    public List<ReportPaymentItem> Payments { get; init; } = [];
    public List<ReportCategoryItem> Categories { get; init; } = [];
    public List<ReportProductItem> Products { get; init; } = [];
    public List<ReportCustomerItem> TopCustomers { get; init; } = [];
    public List<ReportOrderItem> Orders { get; init; } = [];
}

public sealed class ReportQuarterMetric
{
    public int Quarter { get; init; } // 1..4
    public string Label => $"Quý {Quarter}";
    public string ShortLabel => $"Q{Quarter}";
    public int OrderCount { get; init; }
    public int SoldQuantity { get; init; }
    public decimal NetRevenue { get; init; }
    public decimal CostOfGoodsSold { get; init; }
    public decimal GrossProfit => NetRevenue - CostOfGoodsSold;
    public decimal Margin => NetRevenue > 0 ? (GrossProfit / NetRevenue) * 100m : 0m;
}

public sealed class ReportKpiSummary
{
    public decimal ActualRevenue { get; init; }
    public decimal CostOfGoodsSold { get; init; }
    public decimal GrossProfit => ActualRevenue - CostOfGoodsSold;
    public decimal ProfitMargin => ActualRevenue > 0 ? (GrossProfit / ActualRevenue) * 100m : 0m;
    public decimal AverageOrderValue => CompletedOrdersCount > 0 ? ActualRevenue / CompletedOrdersCount : 0m;

    public int TotalOrdersCount { get; init; }
    public int CompletedOrdersCount { get; init; }
    public decimal OrderSuccessRate => TotalOrdersCount > 0 ? (decimal)CompletedOrdersCount / TotalOrdersCount * 100m : 0m;

    public decimal PeriodImportCashflow { get; init; }

    public bool HasComparison { get; init; }
    public decimal? RevenueGrowthPercent { get; init; }
    public decimal PreviousRevenue { get; init; }
}

public sealed class ReportInventorySummary
{
    public int TotalStockUnits { get; init; }
    public int LowStockCount { get; init; }
}

public sealed class ReportChannelItem
{
    public string ChannelKey { get; init; } = string.Empty; // "pos" | "online"
    public string DisplayName { get; init; } = string.Empty;
    public int OrderCount { get; init; }
    public decimal Revenue { get; init; }
    public decimal CostOfGoodsSold { get; init; }
    public decimal GrossProfit => Revenue - CostOfGoodsSold;
    public decimal Percentage { get; init; }
    public string Icon { get; init; } = string.Empty;
}

public sealed class ReportPaymentItem
{
    public string DisplayName { get; init; } = string.Empty;
    public int OrderCount { get; init; }
    public decimal Amount { get; init; }
    public decimal Percentage { get; init; }
    public string Icon { get; init; } = string.Empty;
}

public sealed class ReportCategoryItem
{
    public int CategoryID { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public int ProductCount { get; init; }
    public int SoldQuantity { get; init; }
    public decimal Revenue { get; init; }
    public decimal CostOfGoodsSold { get; init; }
    public decimal GrossProfit => Revenue - CostOfGoodsSold;
    public decimal Margin => Revenue > 0 ? (GrossProfit / Revenue) * 100m : 0m;
    public decimal Percentage { get; init; }
    public string ColorHex { get; init; } = "#2563eb";
    public List<ReportQuarterMetric> QuarterlyMetrics { get; init; } = [];
}

public sealed class ReportProductItem
{
    public int ProductID { get; init; }
    public int CategoryID { get; init; }
    public string ProductName { get; init; } = string.Empty;
    public string CategoryName { get; init; } = "Khác";
    public decimal RetailPrice { get; init; }
    public decimal UnitCost { get; init; }
    public bool HasUnitCost { get; init; }
    public int CurrentStock { get; init; }
    public int SoldQuantity { get; init; }
    public int OrderCount { get; init; }
    public decimal NetRevenue { get; init; }
    public decimal TotalCost { get; init; }
    public decimal GrossProfit => NetRevenue - TotalCost;
    public decimal Margin => NetRevenue > 0 ? (GrossProfit / NetRevenue) * 100m : 0m;
    public List<ReportQuarterMetric> QuarterlyMetrics { get; init; } = [];
}

public sealed class ReportCustomerItem
{
    public string CustomerName { get; init; } = string.Empty;
    public string? Phone { get; init; }
    public int CompletedOrderCount { get; init; }
    public decimal TotalSpent { get; init; }
    public decimal AverageOrderValue => CompletedOrderCount > 0 ? TotalSpent / CompletedOrderCount : 0m;
}

public sealed class ReportOrderItem
{
    public int OrderID { get; init; }
    public int CustomerID { get; init; }
    public DateTime OrderDate { get; init; }
    public string CustomerName { get; init; } = string.Empty;
    public string? CustomerPhone { get; init; }
    public string ChannelKey { get; init; } = "pos";
    public string ChannelLabel { get; init; } = string.Empty;
    public string PaymentGroupKey { get; init; } = string.Empty;
    public string PaymentMethodLabel { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public decimal FinalAmount { get; init; }
    public decimal CostOfGoodsSold { get; init; }
    public decimal GrossProfit => Status == OrderStatus.Completed ? FinalAmount - CostOfGoodsSold : 0m;
    public List<ReportOrderLineItem> Lines { get; init; } = [];
}

public sealed class ReportOrderLineItem
{
    public int ProductID { get; init; }
    public int CategoryID { get; init; }
    public string ProductName { get; init; } = string.Empty;
    public string CategoryName { get; init; } = "Khác";
    public int Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal AllocatedNetRevenue { get; init; }
    public decimal LineCost { get; init; }
}
