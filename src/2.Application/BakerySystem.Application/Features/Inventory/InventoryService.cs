using BakerySystem.Application.Common.Interfaces;
using BakerySystem.Domain.Entities;
using BakerySystem.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BakerySystem.Application.Features.Inventory;

public sealed class ImportLineInput { public int ProductID { get; set; } public int Quantity { get; set; } public decimal UnitPrice { get; set; } }
public sealed class ImportReceiptInput
{
    public int SupplierID { get; set; }
    public int EmployeeID { get; set; }
    public string? Note { get; set; }
    public string Status { get; set; } = ImportReceiptStatus.Completed;
    public List<ImportLineInput> Lines { get; set; } = [];
}
public sealed record ProductSupplierOption(
    int ProductID,
    string ProductName,
    int CurrentStock,
    int SupplierID,
    string SupplierCode,
    string SupplierName,
    decimal PurchasePrice);

public sealed class InventoryService(IBakeryDbContext db)
{
    public Task<List<Supplier>> GetSuppliersAsync(CancellationToken ct = default) => db.Suppliers
        .AsNoTracking()
        .Include(x => x.ImportReceipts)
        .Include(x => x.SupplierProducts).ThenInclude(x => x.Product)
        .OrderBy(x => x.SupplierID)
        .ToListAsync(ct);

    public Task<List<Supplier>> GetActiveSuppliersAsync(CancellationToken ct = default) => db.Suppliers
        .AsNoTracking()
        .Where(x => x.IsActive)
        .OrderBy(x => x.SupplierName)
        .ToListAsync(ct);

    public Task<Supplier?> GetSupplierDetailsAsync(int supplierId, CancellationToken ct = default) => db.Suppliers
        .AsNoTracking()
        .Include(x => x.SupplierProducts).ThenInclude(x => x.Product)
        .FirstOrDefaultAsync(x => x.SupplierID == supplierId, ct);

    public async Task SaveSupplierAsync(Supplier item, CancellationToken ct = default)
    {
        item.SupplierName = item.SupplierName?.Trim() ?? string.Empty;
        item.Phone = item.Phone?.Trim();
        item.Address = item.Address?.Trim() ?? string.Empty;

        if (item.SupplierName.Length == 0)
            throw new InvalidOperationException("Vui lòng nhập tên nhà cung cấp.");
        if (item.SupplierName.Length > 150)
            throw new InvalidOperationException("Tên nhà cung cấp không được vượt quá 150 ký tự.");
        if (string.IsNullOrWhiteSpace(item.Phone))
            throw new InvalidOperationException("Vui lòng nhập số điện thoại nhà cung cấp.");
        if (item.Phone.Length > 20)
            throw new InvalidOperationException("Số điện thoại không được vượt quá 20 ký tự.");
        if (item.Phone.Any(character => !char.IsAsciiDigit(character) && !"+()-. ".Contains(character)) ||
            item.Phone.Count(char.IsAsciiDigit) is < 8 or > 15)
            throw new InvalidOperationException("Số điện thoại cần có từ 8 đến 15 chữ số; chỉ dùng số và các ký tự + ( ) - hoặc khoảng trắng.");
        if (item.Address.Length == 0)
            throw new InvalidOperationException("Vui lòng nhập địa chỉ nhà cung cấp.");
        if (item.Address?.Length > 255)
            throw new InvalidOperationException("Địa chỉ không được vượt quá 255 ký tự.");

        if (item.SupplierID == 0)
        {
            db.Suppliers.Add(item);
        }
        else
        {
            var current = await db.Suppliers.FindAsync([item.SupplierID], ct) ?? throw new InvalidOperationException("Không tìm thấy nhà cung cấp.");
            current.SupplierName = item.SupplierName;
            current.Phone = item.Phone;
            current.Address = item.Address;
            current.IsActive = item.IsActive;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteSupplierAsync(int supplierId, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers
            .Include(x => x.ImportReceipts)
            .FirstOrDefaultAsync(x => x.SupplierID == supplierId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy nhà cung cấp.");

        if (supplier.ImportReceipts.Count > 0)
            throw new InvalidOperationException("Nhà cung cấp đã có phiếu nhập nên không thể xóa. Hãy ngừng hoạt động để ẩn nhà cung cấp này.");

        db.Suppliers.Remove(supplier);
        await db.SaveChangesAsync(ct);
    }

    public async Task SetSupplierStatusAsync(int supplierId, bool isActive, CancellationToken ct = default)
    {
        var supplier = await db.Suppliers
            .Include(x => x.ImportReceipts)
            .FirstOrDefaultAsync(x => x.SupplierID == supplierId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy nhà cung cấp.");

        if (!isActive)
        {
            var pendingReceiptsCount = supplier.ImportReceipts.Count(r => r.Status == ImportReceiptStatus.Pending);
            if (pendingReceiptsCount > 0)
            {
                throw new InvalidOperationException(
                    $"Nhà cung cấp đang có {pendingReceiptsCount} phiếu nhập ở trạng thái 'Chờ nhập kho'. Vui lòng duyệt hoặc hủy các phiếu chờ trước khi ngừng hoạt động nhà cung cấp này.");
            }
        }

        supplier.IsActive = isActive;
        await db.SaveChangesAsync(ct);
    }

    public Task<List<int>> GetSupplierProductIdsAsync(int supplierId, CancellationToken ct = default) =>
        db.SupplierProducts.AsNoTracking().Where(x => x.SupplierID == supplierId)
            .Select(x => x.ProductID).ToListAsync(ct);

    public async Task<Dictionary<int, decimal>> GetSupplierProductPricesAsync(int supplierId, CancellationToken ct = default)
    {
        var links = await db.SupplierProducts.AsNoTracking()
            .Where(x => x.SupplierID == supplierId)
            .ToDictionaryAsync(x => x.ProductID, x => x.PurchasePrice, ct);

        var missingIds = links.Where(kv => kv.Value <= 0).Select(kv => kv.Key).ToArray();
        if (missingIds.Length > 0)
        {
            var latestHistoryPrices = await db.ImportReceiptDetails.AsNoTracking()
                .Where(d => d.ImportReceipt.SupplierID == supplierId && missingIds.Contains(d.ProductID) && d.UnitPrice > 0)
                .OrderByDescending(d => d.ImportReceipt.ReceiptDate)
                .ThenByDescending(d => d.ReceiptID)
                .Select(d => new { d.ProductID, d.UnitPrice })
                .ToListAsync(ct);

            foreach (var item in latestHistoryPrices)
            {
                if (links.TryGetValue(item.ProductID, out var current) && current <= 0)
                {
                    links[item.ProductID] = item.UnitPrice;
                }
            }
        }

        return links;
    }

    public async Task SaveSupplierProductPriceAsync(int supplierId, int productId, decimal purchasePrice, CancellationToken ct = default)
    {
        if (purchasePrice <= 0)
            throw new InvalidOperationException("Giá vốn phải lớn hơn 0.");

        var link = await db.SupplierProducts.FirstOrDefaultAsync(
            x => x.SupplierID == supplierId && x.ProductID == productId, ct)
            ?? throw new InvalidOperationException("Sản phẩm chưa được gán cho nhà cung cấp.");
        link.PurchasePrice = purchasePrice;
        await db.SaveChangesAsync(ct);
    }

    public async Task<Dictionary<int, List<string>>> GetOtherSuppliersByProductAsync(int excludeSupplierId, CancellationToken ct = default)
    {
        var items = await db.SupplierProducts.AsNoTracking()
            .Where(x => x.SupplierID != excludeSupplierId && x.Supplier.IsActive)
            .Select(x => new { x.ProductID, x.Supplier.SupplierName })
            .ToListAsync(ct);

        return items
            .GroupBy(x => x.ProductID)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.SupplierName).Distinct().OrderBy(n => n).ToList());
    }

    public Task<List<Product>> GetProductsForSupplierAsync(int supplierId, CancellationToken ct = default) =>
        db.SupplierProducts.AsNoTracking()
            .Where(x => x.SupplierID == supplierId && x.Supplier.IsActive && x.Product.IsActive)
            .Select(x => x.Product).OrderBy(x => x.ProductName).ToListAsync(ct);

    public Task<List<ProductSupplierOption>> GetActiveProductSupplierOptionsAsync(CancellationToken ct = default) =>
        db.SupplierProducts.AsNoTracking()
            .Where(x => x.Supplier.IsActive && x.Product.IsActive)
            .OrderBy(x => x.Product.ProductName)
            .ThenBy(x => x.Supplier.SupplierName)
            .Select(x => new ProductSupplierOption(
                x.ProductID,
                x.Product.ProductName,
                x.Product.Quantity,
                x.SupplierID,
                x.Supplier.SupplierCode,
                x.Supplier.SupplierName,
                x.PurchasePrice))
            .ToListAsync(ct);

    public async Task SaveSupplierProductsAsync(
        int supplierId,
        IReadOnlyCollection<int> productIds,
        IReadOnlyDictionary<int, decimal>? purchasePrices = null,
        CancellationToken ct = default)
    {
        if (!await db.Suppliers.AnyAsync(x => x.SupplierID == supplierId, ct))
            throw new InvalidOperationException("Không tìm thấy nhà cung cấp.");

        var selectedIds = productIds.Distinct().ToArray();
        var activeProductCount = await db.Products.CountAsync(x => selectedIds.Contains(x.ProductID) && x.IsActive, ct);
        if (activeProductCount != selectedIds.Length)
            throw new InvalidOperationException("Một số sản phẩm không tồn tại hoặc đã ngừng kinh doanh.");

        var current = await db.SupplierProducts.Where(x => x.SupplierID == supplierId).ToListAsync(ct);
        var currentByProductId = current.ToDictionary(x => x.ProductID);

        var historyPrices = await db.ImportReceiptDetails.AsNoTracking()
            .Where(d => d.ImportReceipt.SupplierID == supplierId && selectedIds.Contains(d.ProductID) && d.UnitPrice > 0)
            .OrderByDescending(d => d.ImportReceipt.ReceiptDate)
            .ThenByDescending(d => d.ReceiptID)
            .Select(d => new { d.ProductID, d.UnitPrice })
            .ToListAsync(ct);

        var latestHistoryByProductId = new Dictionary<int, decimal>();
        foreach (var item in historyPrices)
        {
            if (!latestHistoryByProductId.ContainsKey(item.ProductID))
                latestHistoryByProductId[item.ProductID] = item.UnitPrice;
        }

        var selectedPrices = new Dictionary<int, decimal>();
        foreach (var productId in selectedIds)
        {
            decimal price = 0;
            if (purchasePrices is not null && purchasePrices.TryGetValue(productId, out var enteredPrice) && enteredPrice > 0)
                price = enteredPrice;
            else if (currentByProductId.TryGetValue(productId, out var existingLink) && existingLink.PurchasePrice > 0)
                price = existingLink.PurchasePrice;
            else if (latestHistoryByProductId.TryGetValue(productId, out var historyPrice) && historyPrice > 0)
                price = historyPrice;

            selectedPrices[productId] = price;
        }

        var remove = current.Where(x => !selectedIds.Contains(x.ProductID)).ToList();
        if (remove.Count > 0)
            db.SupplierProducts.RemoveRange(remove);

        foreach (var productId in selectedIds)
        {
            if (currentByProductId.TryGetValue(productId, out var link))
                link.PurchasePrice = selectedPrices[productId];
            else
                db.SupplierProducts.Add(new SupplierProduct
                {
                    SupplierID = supplierId,
                    ProductID = productId,
                    PurchasePrice = selectedPrices[productId]
                });
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<int> SaveReceiptAsync(ImportReceiptInput input, CancellationToken ct = default)
    {
        var submittedLines = input.Lines ?? [];
        var enteredLines = submittedLines
            .Where(x => x.ProductID != 0 || x.Quantity != 0 || x.UnitPrice != 0)
            .ToList();

        if (input.SupplierID <= 0)
            throw new InvalidOperationException("Vui lòng chọn nhà cung cấp.");
        if (input.EmployeeID <= 0)
            throw new InvalidOperationException("Vui lòng chọn nhân viên lập phiếu.");
        if (enteredLines.Count == 0)
            throw new InvalidOperationException("Vui lòng thêm ít nhất một sản phẩm vào phiếu nhập.");
        if (enteredLines.Any(x => x.ProductID <= 0 || x.Quantity <= 0 || x.UnitPrice <= 0))
            throw new InvalidOperationException("Kiểm tra sản phẩm, số lượng và đơn giá vốn: tất cả phải lớn hơn 0.");

        var duplicateProduct = enteredLines
            .GroupBy(x => x.ProductID)
            .FirstOrDefault(group => group.Select(x => x.UnitPrice).Distinct().Count() > 1);
        if (duplicateProduct is not null)
            throw new InvalidOperationException("Một sản phẩm không thể có nhiều đơn giá trong cùng phiếu. Hãy gộp số lượng và chọn một đơn giá.");

        var lines = enteredLines
            .GroupBy(x => x.ProductID)
            .Select(group => new ImportLineInput
            {
                ProductID = group.Key,
                Quantity = group.Sum(x => x.Quantity),
                UnitPrice = group.First().UnitPrice
            })
            .ToList();

        if (!await db.Suppliers.AnyAsync(s => s.SupplierID == input.SupplierID && s.IsActive, ct))
            throw new InvalidOperationException("Nhà cung cấp đã chọn không tồn tại hoặc đã ngừng hoạt động.");

        var employee = await db.Employees
            .Include(e => e.Account)
            .FirstOrDefaultAsync(e => e.EmployeeID == input.EmployeeID, ct);
        if (employee is null || employee.Account.Status != AccountStatus.Active)
            throw new InvalidOperationException("Nhân viên lập phiếu không tồn tại hoặc đã bị khóa.");

        var productIds = lines.Select(x => x.ProductID).ToArray();
        var products = await db.Products
            .Where(p => productIds.Contains(p.ProductID) && p.IsActive)
            .ToDictionaryAsync(p => p.ProductID, ct);
        if (products.Count != lines.Count)
            throw new InvalidOperationException("Một số sản phẩm không tồn tại hoặc đã ngừng kinh doanh.");

        var supplierProductLinks = await db.SupplierProducts
            .Where(x => x.SupplierID == input.SupplierID && productIds.Contains(x.ProductID))
            .ToListAsync(ct);
        if (supplierProductLinks.Count != lines.Count)
            throw new InvalidOperationException("Chỉ được nhập các sản phẩm đã được gán cho nhà cung cấp đang chọn. Hãy kiểm tra danh sách sản phẩm của nhà cung cấp.");

        var linePrices = lines.ToDictionary(x => x.ProductID, x => x.UnitPrice);
        foreach (var link in supplierProductLinks)
            link.PurchasePrice = linePrices[link.ProductID];

        var status = input.Status is ImportReceiptStatus.Pending or ImportReceiptStatus.Completed
            ? input.Status
            : ImportReceiptStatus.Completed;

        var receipt = new ImportReceipt
        {
            SupplierID = input.SupplierID,
            EmployeeID = employee.EmployeeID,
            ReceiptDate = DateTime.Now,
            Status = status,
            Note = input.Note?.Trim(),
            TotalAmount = lines.Sum(x => x.Quantity * x.UnitPrice)
        };

        foreach (var line in lines)
        {
            if (status == ImportReceiptStatus.Completed)
            {
                products[line.ProductID].Quantity = checked(products[line.ProductID].Quantity + line.Quantity);
            }

            receipt.ImportReceiptDetails.Add(new ImportReceiptDetail
            {
                ProductID = line.ProductID,
                Quantity = line.Quantity,
                UnitPrice = line.UnitPrice,
                SubTotal = line.Quantity * line.UnitPrice
            });
        }

        db.ImportReceipts.Add(receipt);
        await db.SaveChangesAsync(ct);
        return receipt.ReceiptID;
    }

    public async Task CompleteReceiptAsync(int receiptId, CancellationToken ct = default)
    {
        var receipt = await db.ImportReceipts
            .Include(r => r.ImportReceiptDetails)
            .FirstOrDefaultAsync(r => r.ReceiptID == receiptId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy phiếu nhập kho.");

        if (receipt.Status != ImportReceiptStatus.Pending)
            throw new InvalidOperationException($"Không thể xác nhận phiếu nhập ở trạng thái '{ImportReceiptStatus.GetLabel(receipt.Status)}'. Chỉ áp dụng cho phiếu Chờ nhập kho.");

        if (receipt.ImportReceiptDetails.Count == 0 ||
            receipt.ImportReceiptDetails.Any(d => d.Quantity <= 0 || d.UnitPrice <= 0) ||
            receipt.TotalAmount <= 0)
            throw new InvalidOperationException("Không thể xác nhận phiếu nhập có tổng tiền hoặc đơn giá vốn bằng 0 đ.");

        var productIds = receipt.ImportReceiptDetails.Select(d => d.ProductID).Distinct().ToList();
        var products = await db.Products
            .Where(p => productIds.Contains(p.ProductID))
            .ToDictionaryAsync(p => p.ProductID, ct);

        var links = await db.SupplierProducts
            .Where(sp => sp.SupplierID == receipt.SupplierID && productIds.Contains(sp.ProductID))
            .ToDictionaryAsync(sp => sp.ProductID, ct);

        foreach (var detail in receipt.ImportReceiptDetails)
        {
            if (products.TryGetValue(detail.ProductID, out var product))
            {
                product.Quantity = checked(product.Quantity + detail.Quantity);
            }
            if (links.TryGetValue(detail.ProductID, out var link))
            {
                link.PurchasePrice = detail.UnitPrice;
            }
        }

        receipt.Status = ImportReceiptStatus.Completed;
        await db.SaveChangesAsync(ct);
    }

    public async Task CancelReceiptAsync(int receiptId, string? cancelReason = null, CancellationToken ct = default)
    {
        var receipt = await db.ImportReceipts
            .Include(r => r.ImportReceiptDetails)
            .FirstOrDefaultAsync(r => r.ReceiptID == receiptId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy phiếu nhập kho.");

        if (receipt.Status == ImportReceiptStatus.Cancelled)
            throw new InvalidOperationException("Phiếu nhập này đã bị hủy trước đó.");

        if (receipt.Status != ImportReceiptStatus.Pending)
            throw new InvalidOperationException("Phiếu nhập đã hoàn tất và cộng tồn kho nên đã được khóa chứng từ, không thể hủy.");

        receipt.Status = ImportReceiptStatus.Cancelled;
        if (!string.IsNullOrWhiteSpace(cancelReason))
        {
            receipt.Note = string.IsNullOrWhiteSpace(receipt.Note)
                ? $"[Đã hủy: {cancelReason.Trim()}]"
                : $"{receipt.Note.Trim()} | [Đã hủy: {cancelReason.Trim()}]";
        }

        await db.SaveChangesAsync(ct);
    }
    public Task<List<ImportReceipt>> GetReceiptsAsync(CancellationToken ct = default) => db.ImportReceipts.AsNoTracking().Include(x => x.Supplier).Include(x => x.Employee).Include(x => x.ImportReceiptDetails).ThenInclude(x => x.Product).OrderByDescending(x => x.ReceiptDate).ToListAsync(ct);
    public Task<List<ImportReceipt>> GetReceiptsBySupplierAsync(int supplierId, CancellationToken ct = default) => db.ImportReceipts
        .AsNoTracking()
        .Where(x => x.SupplierID == supplierId)
        .Include(x => x.Employee)
        .Include(x => x.ImportReceiptDetails).ThenInclude(x => x.Product)
        .OrderByDescending(x => x.ReceiptDate)
        .ThenByDescending(x => x.ReceiptID)
        .ToListAsync(ct);
    public Task<List<Product>> GetProductsAsync(CancellationToken ct = default) => db.Products.AsNoTracking().Include(p => p.Category).Where(p => p.IsActive).OrderBy(p => p.ProductName).ToListAsync(ct);
    public Task<List<Category>> GetCategoriesAsync(CancellationToken ct = default) => db.Categories.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.CategoryName).ToListAsync(ct);
}

public sealed record PromotionProductRule(int ProductID, decimal DiscountPercent, decimal? MaxDiscountAmount);

public sealed record PromotionVoucherRule(
    int VoucherID,
    string VoucherCode,
    string VoucherName,
    string VoucherType,
    decimal MinOrderAmount,
    decimal DiscountPercent,
    decimal? DiscountAmount,
    decimal? MaxDiscountAmount,
    decimal? MinCustomerTotalSpent,
    int? UsageLimit,
    string Status = "Active");

public sealed class PromotionService(IBakeryDbContext db)
{
    public const int MaxActivePromotions = 2;

    public static bool IsInActiveDateRange(DateTime startDate, DateTime endDate, DateTime? referenceDate = null)
    {
        var today = (referenceDate ?? DateTime.Today).Date;
        return startDate.Date <= today && endDate.Date >= today;
    }

    public Task<int> CountActivePromotionsAsync(int? excludePromotionId = null, CancellationToken ct = default)
    {
        var today = DateTime.Today;
        return db.Promotions.CountAsync(p =>
            p.Status == PromotionStatus.Active
            && p.StartDate <= today
            && p.EndDate >= today
            && (!excludePromotionId.HasValue || p.PromotionID != excludePromotionId.Value), ct);
    }

    private async Task EnsureActivePromotionLimitAsync(int? excludePromotionId, DateTime startDate, DateTime endDate, string targetStatus, CancellationToken ct)
    {
        if (targetStatus != PromotionStatus.Active || !IsInActiveDateRange(startDate, endDate))
            return;

        var activeCount = await CountActivePromotionsAsync(excludePromotionId, ct);
        if (activeCount >= MaxActivePromotions)
            throw new InvalidOperationException(
                $"Hệ thống chỉ cho phép tối đa {MaxActivePromotions} chương trình khuyến mãi đang hoạt động cùng lúc. Vui lòng tạm dừng một chương trình đang áp dụng trước khi kích hoạt hoặc tạo mới.");
    }

    public Task<List<Promotion>> GetAsync(CancellationToken ct = default) => db.Promotions.AsNoTracking()
        .Include(p => p.PromotionInvoice)
        .Include(p => p.PromotionOrderTier)
        .Include(p => p.Vouchers)
        .Include(p => p.PromotionProducts).ThenInclude(x => x.Product)
        .OrderByDescending(p => p.StartDate).ToListAsync(ct);

    public Task<Promotion?> GetByIdAsync(int promotionId, CancellationToken ct = default) => db.Promotions
        .AsNoTracking()
        .Include(p => p.PromotionInvoice)
        .Include(p => p.PromotionOrderTier)
        .Include(p => p.Vouchers)
        .Include(p => p.PromotionProducts).ThenInclude(x => x.Product)
        .FirstOrDefaultAsync(p => p.PromotionID == promotionId, ct);

    public Task<List<Order>> GetOrdersUsingAsync(int promotionId, CancellationToken ct = default) => db.Orders
        .AsNoTracking()
        .Include(o => o.Customer)
        .Include(o => o.Voucher)
        .Where(o => o.PromotionID == promotionId)
        .OrderByDescending(o => o.OrderDate)
        .ToListAsync(ct);

    public async Task SaveAsync(
        Promotion campaign,
        bool useInvoiceCondition,
        bool useProductCondition,
        decimal invoicePercent,
        decimal minimum,
        decimal? invoiceCap,
        IReadOnlyCollection<PromotionProductRule> productRules,
        int? usageLimit = null,
        decimal? invoiceDiscountAmount = null,
        bool isCustomerVoucher = false,
        decimal? minCustomerTotalSpent = null,
        string initialStatus = PromotionStatus.Active,
        IReadOnlyCollection<PromotionVoucherRule>? voucherRules = null,
        CancellationToken ct = default)
    {
        if (initialStatus is not (PromotionStatus.Active or PromotionStatus.Inactive or PromotionStatus.Draft))
            throw new InvalidOperationException("Trạng thái chương trình không hợp lệ.");

        campaign.PromotionCode = campaign.PromotionCode.Trim().ToUpperInvariant();
        campaign.StartDate = campaign.StartDate.Date;
        campaign.EndDate = campaign.EndDate.Date;
        if (campaign.PromotionCode.Length == 0 || campaign.StartDate > campaign.EndDate)
            throw new InvalidOperationException("Vui lòng nhập mã khuyến mãi hợp lệ và ngày bắt đầu không lớn hơn ngày kết thúc.");

        var normalizedRules = productRules
            .GroupBy(r => r.ProductID)
            .Select(g => g.Last())
            .ToList();

        var normalizedVouchers = NormalizeAndValidateVoucherRules(voucherRules, campaign.PromotionName);
        var hasVoucherRules = normalizedVouchers.Count > 0;

        var hasValidInvoice = hasVoucherRules || ((useInvoiceCondition || isCustomerVoucher) && (
            (invoiceDiscountAmount is > 0 && minimum >= 0) ||
            (invoicePercent > 0 && invoicePercent <= 100 && minimum >= 0 && invoiceCap is > 0)
        ));
        var hasValidProduct = useProductCondition && normalizedRules.Count > 0 &&
            normalizedRules.All(r => r.DiscountPercent > 0 && r.DiscountPercent <= 100 && r.MaxDiscountAmount is > 0);

        if (!hasValidInvoice && !hasValidProduct)
            throw new InvalidOperationException("Vui lòng cấu hình ít nhất 1 Voucher hợp lệ hoặc chọn món bánh áp dụng (tỷ lệ giảm 1-100%, số tiền giảm và mức trần > 0).");

        if (isCustomerVoucher && minCustomerTotalSpent is < 0)
            throw new InvalidOperationException("Tổng chi tiêu tích lũy tối thiểu của khách hàng không được âm.");

        if (useProductCondition)
        {
            var selectedIds = normalizedRules.Select(r => r.ProductID).ToArray();
            var activeProductCount = await db.Products
                .CountAsync(p => selectedIds.Contains(p.ProductID) && p.IsActive, ct);
            if (activeProductCount != selectedIds.Length)
                throw new InvalidOperationException("Một số sản phẩm đã chọn không tồn tại hoặc đã ngừng kinh doanh.");
        }
        if (await db.Promotions.AnyAsync(p => p.PromotionCode == campaign.PromotionCode, ct)) throw new InvalidOperationException("Mã chương trình đã tồn tại.");
        if (hasVoucherRules)
        {
            var codes = normalizedVouchers.Select(v => v.VoucherCode).ToArray();
            var dupCode = await db.PromotionVouchers
                .Where(v => codes.Contains(v.VoucherCode))
                .Select(v => v.VoucherCode)
                .FirstOrDefaultAsync(ct);
            if (dupCode is not null)
                throw new InvalidOperationException($"Mã voucher '{dupCode}' đã tồn tại trong hệ thống.");
        }

        await EnsureActivePromotionLimitAsync(null, campaign.StartDate, campaign.EndDate, initialStatus, ct);
        campaign.PromotionType = hasVoucherRules
            ? (normalizedVouchers.All(v => v.VoucherType == PromotionType.Customer) ? PromotionType.Customer : PromotionType.Invoice)
            : isCustomerVoucher
                ? PromotionType.Customer
                : (useInvoiceCondition, useProductCondition) switch
                {
                    (true, true) => "InvoiceProduct",
                    (true, false) => PromotionType.Invoice,
                    _ => PromotionType.Product
                };
        campaign.Status = initialStatus;
        db.Promotions.Add(campaign);

        if (hasVoucherRules)
        {
            foreach (var vr in normalizedVouchers)
            {
                campaign.Vouchers.Add(new PromotionVoucher
                {
                    Promotion = campaign,
                    VoucherCode = vr.VoucherCode,
                    VoucherName = vr.VoucherName,
                    VoucherType = vr.VoucherType,
                    MinOrderAmount = vr.MinOrderAmount,
                    DiscountPercent = vr.DiscountAmount is > 0 ? 0 : vr.DiscountPercent,
                    DiscountAmount = vr.DiscountAmount is > 0 ? vr.DiscountAmount : null,
                    MaxDiscountAmount = vr.DiscountAmount is > 0 ? null : vr.MaxDiscountAmount,
                    MinCustomerTotalSpent = vr.VoucherType == PromotionType.Customer && vr.MinCustomerTotalSpent is > 0 ? vr.MinCustomerTotalSpent : null,
                    UsageLimit = vr.UsageLimit is > 0 ? vr.UsageLimit : null,
                    Status = vr.Status == PromotionStatus.Inactive ? PromotionStatus.Inactive : PromotionStatus.Active
                });
            }
        }
        else if (useInvoiceCondition || isCustomerVoucher)
        {
            var singleCode = campaign.PromotionCode;
            if (!await db.PromotionVouchers.AnyAsync(v => v.VoucherCode == singleCode, ct))
            {
                campaign.Vouchers.Add(new PromotionVoucher
                {
                    Promotion = campaign,
                    VoucherCode = singleCode,
                    VoucherName = string.IsNullOrWhiteSpace(campaign.PromotionName) ? singleCode : campaign.PromotionName.Trim(),
                    VoucherType = isCustomerVoucher ? PromotionType.Customer : PromotionType.Invoice,
                    MinOrderAmount = minimum,
                    DiscountPercent = invoiceDiscountAmount is > 0 ? 0 : invoicePercent,
                    DiscountAmount = invoiceDiscountAmount is > 0 ? invoiceDiscountAmount : null,
                    MaxDiscountAmount = invoiceDiscountAmount is > 0 ? null : invoiceCap,
                    MinCustomerTotalSpent = isCustomerVoucher && minCustomerTotalSpent is > 0 ? minCustomerTotalSpent : null,
                    UsageLimit = usageLimit is > 0 ? usageLimit : null,
                    Status = PromotionStatus.Active
                });
            }
        }

        if (useProductCondition)
            foreach (var rule in normalizedRules)
                campaign.PromotionProducts.Add(new PromotionProduct
                {
                    Promotion = campaign,
                    ProductID = rule.ProductID,
                    DiscountPercent = rule.DiscountPercent,
                    MaxDiscountAmount = rule.MaxDiscountAmount
                });
        await db.SaveChangesAsync(ct);
    }

    private static List<PromotionVoucherRule> NormalizeAndValidateVoucherRules(
        IReadOnlyCollection<PromotionVoucherRule>? voucherRules,
        string fallbackCampaignName)
    {
        if (voucherRules is null || voucherRules.Count == 0)
            return [];

        var result = new List<PromotionVoucherRule>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in voucherRules)
        {
            var code = (raw.VoucherCode ?? string.Empty).Trim().ToUpperInvariant();
            if (code.Length == 0)
                throw new InvalidOperationException("Mã voucher con không được để trống.");
            if (!seen.Add(code))
                throw new InvalidOperationException($"Mã voucher '{code}' bị trùng lặp trong cùng chương trình.");

            var vType = string.Equals(raw.VoucherType, PromotionType.Customer, StringComparison.OrdinalIgnoreCase)
                ? PromotionType.Customer
                : PromotionType.Invoice;

            if (raw.MinOrderAmount < 0)
                throw new InvalidOperationException($"Voucher '{code}': Giá trị đơn tối thiểu không được âm.");
            if (raw.DiscountAmount is > 0)
            {
                // OK fixed amount
            }
            else if (raw.DiscountPercent is > 0 and <= 100 && raw.MaxDiscountAmount is > 0)
            {
                // OK percent with cap
            }
            else
            {
                throw new InvalidOperationException($"Voucher '{code}': Vui lòng nhập tỷ lệ giảm (1-100%) kèm mức trần > 0, hoặc số tiền giảm cố định > 0.");
            }

            if (vType == PromotionType.Customer && raw.MinCustomerTotalSpent is < 0)
                throw new InvalidOperationException($"Voucher '{code}': Tổng chi tiêu tích lũy tối thiểu không được âm.");

            var name = string.IsNullOrWhiteSpace(raw.VoucherName)
                ? (string.IsNullOrWhiteSpace(fallbackCampaignName) ? code : fallbackCampaignName.Trim())
                : raw.VoucherName.Trim();

            result.Add(raw with { VoucherCode = code, VoucherName = name, VoucherType = vType });
        }

        return result;
    }

    public async Task<HashSet<int>> GetUsedVoucherIdsAsync(CancellationToken ct = default) =>
        (await db.Orders.AsNoTracking()
            .Where(o => o.VoucherID.HasValue)
            .Select(o => o.VoucherID!.Value)
            .Distinct()
            .ToListAsync(ct))
        .ToHashSet();

    public async Task<PromotionVoucher> AddVoucherAsync(int promotionId, PromotionVoucherRule rule, CancellationToken ct = default)
    {
        var promo = await db.Promotions.FirstOrDefaultAsync(p => p.PromotionID == promotionId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy chương trình khuyến mãi.");

        var validated = NormalizeAndValidateVoucherRules([rule], promo.PromotionName)[0];
        if (await db.PromotionVouchers.AnyAsync(v => v.VoucherCode == validated.VoucherCode, ct))
            throw new InvalidOperationException($"Mã voucher '{validated.VoucherCode}' đã tồn tại trong hệ thống.");

        var entity = new PromotionVoucher
        {
            PromotionID = promotionId,
            VoucherCode = validated.VoucherCode,
            VoucherName = validated.VoucherName,
            VoucherType = validated.VoucherType,
            MinOrderAmount = validated.MinOrderAmount,
            DiscountPercent = validated.DiscountAmount is > 0 ? 0 : validated.DiscountPercent,
            DiscountAmount = validated.DiscountAmount is > 0 ? validated.DiscountAmount : null,
            MaxDiscountAmount = validated.DiscountAmount is > 0 ? null : validated.MaxDiscountAmount,
            MinCustomerTotalSpent = validated.VoucherType == PromotionType.Customer && validated.MinCustomerTotalSpent is > 0
                ? validated.MinCustomerTotalSpent
                : null,
            UsageLimit = validated.UsageLimit is > 0 ? validated.UsageLimit : null,
            Status = PromotionStatus.Active
        };

        db.PromotionVouchers.Add(entity);
        await db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateVoucherAsync(PromotionVoucherRule rule, CancellationToken ct = default)
    {
        var current = await db.PromotionVouchers
            .Include(v => v.Promotion)
            .FirstOrDefaultAsync(v => v.VoucherID == rule.VoucherID, ct)
            ?? throw new InvalidOperationException("Không tìm thấy voucher cần cập nhật.");

        var usedOrderCount = await db.Orders.CountAsync(
            o => o.VoucherID == current.VoucherID && o.Status != OrderStatus.Cancelled, ct);
        var effectiveUsedCount = Math.Max(current.UsedCount, usedOrderCount);
        var hasUsed = effectiveUsedCount > 0 || await db.Orders.AnyAsync(o => o.VoucherID == current.VoucherID, ct);
        var validated = NormalizeAndValidateVoucherRules([rule], current.Promotion?.PromotionName ?? current.VoucherName)[0];

        if (validated.UsageLimit is > 0 && validated.UsageLimit.Value < effectiveUsedCount)
            throw new InvalidOperationException($"Giới hạn lượt sử dụng ({validated.UsageLimit.Value}) không được nhỏ hơn số lượt đã dùng ({effectiveUsedCount} lượt).");

        if (await db.PromotionVouchers.AnyAsync(v => v.VoucherID != current.VoucherID && v.VoucherCode == validated.VoucherCode, ct))
            throw new InvalidOperationException($"Mã voucher '{validated.VoucherCode}' đã tồn tại.");

        current.VoucherName = validated.VoucherName;
        current.UsageLimit = validated.UsageLimit is > 0 ? validated.UsageLimit : null;

        if (!hasUsed)
        {
            current.VoucherCode = validated.VoucherCode;
            current.VoucherType = validated.VoucherType;
            current.MinOrderAmount = validated.MinOrderAmount;
            current.DiscountPercent = validated.DiscountAmount is > 0 ? 0 : validated.DiscountPercent;
            current.DiscountAmount = validated.DiscountAmount is > 0 ? validated.DiscountAmount : null;
            current.MaxDiscountAmount = validated.DiscountAmount is > 0 ? null : validated.MaxDiscountAmount;
            current.MinCustomerTotalSpent = validated.VoucherType == PromotionType.Customer && validated.MinCustomerTotalSpent is > 0
                ? validated.MinCustomerTotalSpent
                : null;
        }
        else if (!string.Equals(current.VoucherCode, validated.VoucherCode, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Không thể đổi mã của voucher đã phát sinh đơn hàng.");
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task ToggleVoucherStatusAsync(int voucherId, CancellationToken ct = default)
    {
        var voucher = await db.PromotionVouchers.FirstOrDefaultAsync(v => v.VoucherID == voucherId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy voucher.");
        voucher.Status = voucher.Status == PromotionStatus.Active ? PromotionStatus.Inactive : PromotionStatus.Active;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteUnusedVoucherAsync(int voucherId, CancellationToken ct = default)
    {
        var voucher = await db.PromotionVouchers.FirstOrDefaultAsync(v => v.VoucherID == voucherId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy voucher.");
        if (await db.Orders.AnyAsync(o => o.VoucherID == voucherId, ct))
            throw new InvalidOperationException("Voucher này đã có đơn hàng sử dụng nên không thể xóa. Hãy tạm dừng để bảo toàn lịch sử.");

        db.PromotionVouchers.Remove(voucher);
        await db.SaveChangesAsync(ct);
    }

    public async Task SyncUsedCountAsync(int promotionId, int count, CancellationToken ct = default)
    {
        var invoice = await db.PromotionInvoices.FirstOrDefaultAsync(pi => pi.PromotionID == promotionId, ct);
        if (invoice != null && invoice.UsedCount != count)
        {
            invoice.UsedCount = count;
            await db.SaveChangesAsync(ct);
        }
    }

    public Task<bool> HasBeenUsedAsync(int promotionId, CancellationToken ct = default) =>
        db.Orders.AnyAsync(o => o.PromotionID == promotionId, ct);

    public async Task<HashSet<int>> GetUsedPromotionIdsAsync(CancellationToken ct = default) =>
        (await db.Orders.AsNoTracking()
            .Where(o => o.PromotionID.HasValue)
            .Select(o => o.PromotionID!.Value)
            .Distinct()
            .ToListAsync(ct))
        .ToHashSet();

    public async Task DeleteUnusedAsync(int promotionId, CancellationToken ct = default)
    {
        var promotion = await db.Promotions.FirstOrDefaultAsync(p => p.PromotionID == promotionId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy chương trình khuyến mãi.");
        if (await HasBeenUsedAsync(promotionId, ct))
            throw new InvalidOperationException("Khuyến mãi đã được dùng trong đơn hàng nên không thể xóa. Hãy giữ hồ sơ để bảo toàn lịch sử.");
        if (promotion.Status == PromotionStatus.Active && promotion.EndDate.Date >= DateTime.Today)
            throw new InvalidOperationException("Khuyến mãi còn hạn và đang hoạt động. Hãy tạm dừng trước khi xóa.");
        db.Promotions.Remove(promotion);
        await db.SaveChangesAsync(ct);
    }

    public async Task SetStatusAsync(int promotionId, string status, CancellationToken ct = default)
    {
        if (status is not (PromotionStatus.Active or PromotionStatus.Inactive or PromotionStatus.Draft))
            throw new InvalidOperationException("Trạng thái chương trình không hợp lệ.");
        if (status == PromotionStatus.Draft && await HasBeenUsedAsync(promotionId, ct))
            throw new InvalidOperationException("Khuyến mãi đã được dùng trong đơn hàng, không thể chuyển về nháp.");

        var promotion = await db.Promotions
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.PromotionID == promotionId, ct)
            ?? throw new InvalidOperationException("Không tìm thấy chương trình khuyến mãi.");

        if (status == PromotionStatus.Active)
            await EnsureActivePromotionLimitAsync(promotionId, promotion.StartDate, promotion.EndDate, status, ct);

        var updated = await db.Promotions
            .Where(p => p.PromotionID == promotionId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(p => p.Status, status), ct);
        if (updated == 0)
            throw new InvalidOperationException("Không tìm thấy chương trình khuyến mãi.");
    }

    public async Task UpdateAsync(
        Promotion campaign,
        bool useInvoiceCondition,
        bool useProductCondition,
        decimal invoicePercent,
        decimal minimum,
        decimal? invoiceCap,
        IReadOnlyCollection<PromotionProductRule> productRules,
        bool hasBeenUsed,
        int? usageLimit = null,
        decimal? invoiceDiscountAmount = null,
        bool isCustomerVoucher = false,
        decimal? minCustomerTotalSpent = null,
        IReadOnlyCollection<PromotionVoucherRule>? voucherRules = null,
        CancellationToken ct = default)
    {
        var current = await db.Promotions
            .Include(p => p.PromotionInvoice)
            .Include(p => p.Vouchers)
            .Include(p => p.PromotionProducts)
            .FirstOrDefaultAsync(p => p.PromotionID == campaign.PromotionID, ct)
            ?? throw new InvalidOperationException("Không tìm thấy chương trình khuyến mãi.");
        var originalCode = current.PromotionCode;

        campaign.PromotionCode = campaign.PromotionCode.Trim().ToUpperInvariant();
        campaign.StartDate = campaign.StartDate.Date;
        campaign.EndDate = campaign.EndDate.Date;
        if (campaign.PromotionCode.Length == 0 || campaign.StartDate > campaign.EndDate)
            throw new InvalidOperationException("Vui lòng kiểm tra mã và thời hạn.");
        if (await db.Promotions.AnyAsync(p => p.PromotionID != campaign.PromotionID && p.PromotionCode == campaign.PromotionCode, ct))
            throw new InvalidOperationException("Mã chương trình đã tồn tại.");

        await EnsureActivePromotionLimitAsync(current.PromotionID, campaign.StartDate, campaign.EndDate, current.Status, ct);

        current.PromotionName = string.IsNullOrWhiteSpace(campaign.PromotionName) ? campaign.PromotionCode : campaign.PromotionName.Trim();
        current.Description = campaign.Description?.Trim();
        current.StartDate = campaign.StartDate;
        current.EndDate = campaign.EndDate;

        if (!hasBeenUsed)
        {
            var normalizedRules = productRules
                .GroupBy(r => r.ProductID)
                .Select(g => g.Last())
                .ToList();

            var normalizedVouchers = NormalizeAndValidateVoucherRules(voucherRules, current.PromotionName);
            var hasVoucherRules = normalizedVouchers.Count > 0;

            var hasValidInvoice = hasVoucherRules || ((useInvoiceCondition || isCustomerVoucher) && (
                (invoiceDiscountAmount is > 0 && minimum >= 0) ||
                (invoicePercent > 0 && invoicePercent <= 100 && minimum >= 0 && invoiceCap is > 0)
            ));
            var hasValidProduct = useProductCondition && normalizedRules.Count > 0 &&
                normalizedRules.All(r => r.DiscountPercent > 0 && r.DiscountPercent <= 100 && r.MaxDiscountAmount is > 0);

            if (!hasValidInvoice && !hasValidProduct)
                throw new InvalidOperationException("Vui lòng cấu hình ít nhất 1 Voucher hợp lệ hoặc chọn món bánh áp dụng.");

            if (isCustomerVoucher && minCustomerTotalSpent is < 0)
                throw new InvalidOperationException("Tổng chi tiêu tích lũy tối thiểu của khách hàng không được âm.");

            if (useProductCondition)
            {
                var selectedIds = normalizedRules.Select(r => r.ProductID).ToArray();
                var activeProductCount = await db.Products
                    .CountAsync(p => selectedIds.Contains(p.ProductID) && p.IsActive, ct);
                if (activeProductCount != selectedIds.Length)
                    throw new InvalidOperationException("Một số sản phẩm đã chọn không tồn tại hoặc đã ngừng kinh doanh.");
            }

            if (hasVoucherRules)
            {
                var codes = normalizedVouchers.Select(v => v.VoucherCode).ToArray();
                var dupCode = await db.PromotionVouchers
                    .Where(v => v.PromotionID != current.PromotionID && codes.Contains(v.VoucherCode))
                    .Select(v => v.VoucherCode)
                    .FirstOrDefaultAsync(ct);
                if (dupCode is not null)
                    throw new InvalidOperationException($"Mã voucher '{dupCode}' đã tồn tại ở chương trình khác.");
            }

            current.PromotionCode = campaign.PromotionCode;
            current.PromotionType = hasVoucherRules
                ? (normalizedVouchers.All(v => v.VoucherType == PromotionType.Customer) ? PromotionType.Customer : PromotionType.Invoice)
                : isCustomerVoucher
                    ? PromotionType.Customer
                    : (useInvoiceCondition, useProductCondition) switch
                    {
                        (true, true) => "InvoiceProduct",
                        (true, false) => PromotionType.Invoice,
                        _ => PromotionType.Product
                    };
            if (current.PromotionInvoice is not null)
                db.PromotionInvoices.Remove(current.PromotionInvoice);
            if (current.Vouchers.Count > 0)
                db.PromotionVouchers.RemoveRange(current.Vouchers);
            if (current.PromotionProducts.Count > 0)
                db.PromotionProducts.RemoveRange(current.PromotionProducts);

            if (hasVoucherRules)
            {
                foreach (var vr in normalizedVouchers)
                {
                    current.Vouchers.Add(new PromotionVoucher
                    {
                        Promotion = current,
                        VoucherCode = vr.VoucherCode,
                        VoucherName = vr.VoucherName,
                        VoucherType = vr.VoucherType,
                        MinOrderAmount = vr.MinOrderAmount,
                        DiscountPercent = vr.DiscountAmount is > 0 ? 0 : vr.DiscountPercent,
                        DiscountAmount = vr.DiscountAmount is > 0 ? vr.DiscountAmount : null,
                        MaxDiscountAmount = vr.DiscountAmount is > 0 ? null : vr.MaxDiscountAmount,
                        MinCustomerTotalSpent = vr.VoucherType == PromotionType.Customer && vr.MinCustomerTotalSpent is > 0 ? vr.MinCustomerTotalSpent : null,
                        UsageLimit = vr.UsageLimit is > 0 ? vr.UsageLimit : null,
                        Status = vr.Status == PromotionStatus.Inactive ? PromotionStatus.Inactive : PromotionStatus.Active
                    });
                }
            }
            else if (useInvoiceCondition || isCustomerVoucher)
            {
                current.Vouchers.Add(new PromotionVoucher
                {
                    Promotion = current,
                    VoucherCode = campaign.PromotionCode,
                    VoucherName = current.PromotionName,
                    VoucherType = isCustomerVoucher ? PromotionType.Customer : PromotionType.Invoice,
                    MinOrderAmount = minimum,
                    DiscountPercent = invoiceDiscountAmount is > 0 ? 0 : invoicePercent,
                    DiscountAmount = invoiceDiscountAmount is > 0 ? invoiceDiscountAmount : null,
                    MaxDiscountAmount = invoiceDiscountAmount is > 0 ? null : invoiceCap,
                    MinCustomerTotalSpent = isCustomerVoucher && minCustomerTotalSpent is > 0 ? minCustomerTotalSpent : null,
                    UsageLimit = usageLimit is > 0 ? usageLimit : null,
                    Status = PromotionStatus.Active
                });
            }

            if (useProductCondition)
                foreach (var rule in normalizedRules)
                    current.PromotionProducts.Add(new PromotionProduct
                    {
                        Promotion = current,
                        ProductID = rule.ProductID,
                        DiscountPercent = rule.DiscountPercent,
                        MaxDiscountAmount = rule.MaxDiscountAmount
                    });
        }
        else
        {
            if (current.PromotionInvoice is not null)
            {
                if (usageLimit is > 0 && usageLimit.Value < current.PromotionInvoice.UsedCount)
                    throw new InvalidOperationException($"Giới hạn lượt sử dụng ({usageLimit.Value}) không được nhỏ hơn số lượt đã dùng ({current.PromotionInvoice.UsedCount} lượt).");
                current.PromotionInvoice.UsageLimit = usageLimit;
            }

            if (voucherRules is { Count: > 0 } && current.Vouchers.Count > 0)
            {
                foreach (var vr in voucherRules)
                {
                    var existingVoucher = current.Vouchers.FirstOrDefault(v =>
                        (vr.VoucherID > 0 && v.VoucherID == vr.VoucherID)
                        || string.Equals(v.VoucherCode, vr.VoucherCode, StringComparison.OrdinalIgnoreCase));
                    if (existingVoucher is null) continue;

                    if (vr.UsageLimit is > 0 && vr.UsageLimit.Value < existingVoucher.UsedCount)
                        throw new InvalidOperationException($"Voucher {existingVoucher.VoucherCode}: giới hạn lượt sử dụng ({vr.UsageLimit.Value}) không được nhỏ hơn số lượt đã dùng ({existingVoucher.UsedCount} lượt).");

                    if (!string.IsNullOrWhiteSpace(vr.VoucherName))
                        existingVoucher.VoucherName = vr.VoucherName.Trim();
                    existingVoucher.UsageLimit = vr.UsageLimit is > 0 ? vr.UsageLimit : null;
                }
            }

            if (originalCode != campaign.PromotionCode)
                throw new InvalidOperationException("Không thể đổi mã hoặc điều kiện của chương trình đã có đơn hàng sử dụng.");
        }

        await db.SaveChangesAsync(ct);
    }
}
