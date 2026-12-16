using BakerySystem.Domain.Entities;
using BakerySystem.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace BakerySystem.Infrastructure.Data;

public static class BakeryDataSeeder
{
    public static async Task EnsureDatabaseSchemaAsync(BakeryDbContext context)
    {
        try
        {
            await context.Database.ExecuteSqlRawAsync(@"
                IF COL_LENGTH('Employee', 'Position') IS NULL
                BEGIN
                    ALTER TABLE [Employee] ADD [Position] nvarchar(50) NOT NULL DEFAULT N'Thu ngân';
                END;

                -- 1. Bổ sung cột IsActive cho Category nếu thiếu
                IF COL_LENGTH('Supplier', 'IsActive') IS NULL
                BEGIN
                    ALTER TABLE [Supplier] ADD [IsActive] bit NOT NULL DEFAULT 1;
                END;

                IF COL_LENGTH('Category', 'IsActive') IS NULL
                BEGIN
                    ALTER TABLE [Category] ADD [IsActive] bit NOT NULL DEFAULT 1;
                END;

                -- 2. Bổ sung cột IsActive cho Product nếu thiếu
                IF COL_LENGTH('Product', 'IsActive') IS NULL
                BEGIN
                    ALTER TABLE [Product] ADD [IsActive] bit NOT NULL DEFAULT 1;
                END;

                IF OBJECT_ID(N'[SupplierProduct]', N'U') IS NULL
                BEGIN
                    CREATE TABLE [SupplierProduct] (
                        [SupplierID] int NOT NULL,
                        [ProductID] int NOT NULL,
                        CONSTRAINT [PK_SupplierProduct] PRIMARY KEY ([SupplierID], [ProductID]),
                        CONSTRAINT [FK_SupplierProduct_Supplier_SupplierID] FOREIGN KEY ([SupplierID]) REFERENCES [Supplier] ([SupplierID]) ON DELETE CASCADE,
                        CONSTRAINT [FK_SupplierProduct_Product_ProductID] FOREIGN KEY ([ProductID]) REFERENCES [Product] ([ProductID])
                    );
                END;

                IF COL_LENGTH(N'[SupplierProduct]', N'PurchasePrice') IS NULL
                BEGIN
                    ALTER TABLE [SupplierProduct] ADD [PurchasePrice] decimal(18,2) NOT NULL CONSTRAINT [DF_SupplierProduct_PurchasePrice] DEFAULT (0);
                END

                -- Gỡ bỏ Unique Index cũ trên ProductID (nếu có) để hỗ trợ quan hệ N-N: 1 bánh có thể nhập từ nhiều nhà cung cấp
                IF OBJECT_ID(N'[SupplierProduct]', N'U') IS NOT NULL
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM sys.indexes
                        WHERE [name] = N'UX_SupplierProduct_ProductID'
                          AND [object_id] = OBJECT_ID(N'[SupplierProduct]')
                    )
                    BEGIN
                        DROP INDEX [UX_SupplierProduct_ProductID] ON [SupplierProduct];
                    END;

                    IF EXISTS (
                        SELECT 1 FROM sys.indexes
                        WHERE [name] = N'UQ_SupplierProduct_ProductID'
                          AND [object_id] = OBJECT_ID(N'[SupplierProduct]')
                    )
                    BEGIN
                        DROP INDEX [UQ_SupplierProduct_ProductID] ON [SupplierProduct];
                    END;
                END;

                -- Đồng bộ các cặp (SupplierID, ProductID) từng nhập trong lịch sử phiếu nhập kho
                IF OBJECT_ID(N'[ImportReceiptDetail]', N'U') IS NOT NULL
                BEGIN
                    INSERT INTO [SupplierProduct] ([SupplierID], [ProductID])
                    SELECT DISTINCT r.[SupplierID], d.[ProductID]
                    FROM [ImportReceipt] r
                    INNER JOIN [ImportReceiptDetail] d ON d.[ReceiptID] = r.[ReceiptID]
                    WHERE NOT EXISTS (
                        SELECT 1 FROM [SupplierProduct] sp
                        WHERE sp.[SupplierID] = r.[SupplierID]
                          AND sp.[ProductID] = d.[ProductID]
                    );

                    -- Tự động đồng bộ PurchasePrice theo từng cặp (SupplierID, ProductID) từ lần nhập gần nhất của nhà cung cấp đó
                    ;WITH LatestSupplierImportPrice AS (
                        SELECT r.[SupplierID], d.[ProductID], d.[UnitPrice],
                               ROW_NUMBER() OVER (PARTITION BY r.[SupplierID], d.[ProductID] ORDER BY r.[ReceiptDate] DESC, r.[ReceiptID] DESC) AS rn
                        FROM [ImportReceiptDetail] d
                        INNER JOIN [ImportReceipt] r ON r.[ReceiptID] = d.[ReceiptID]
                        WHERE d.[UnitPrice] > 0
                    )
                    UPDATE sp
                    SET sp.[PurchasePrice] = lip.[UnitPrice]
                    FROM [SupplierProduct] sp
                    INNER JOIN LatestSupplierImportPrice lip
                        ON lip.[SupplierID] = sp.[SupplierID]
                       AND lip.[ProductID] = sp.[ProductID]
                       AND lip.rn = 1
                    WHERE sp.[PurchasePrice] <= 0;
                END;

                -- Bổ sung cột Status cho ImportReceipt nếu thiếu
                IF COL_LENGTH('ImportReceipt', 'Status') IS NULL
                BEGIN
                    ALTER TABLE [ImportReceipt] ADD [Status] varchar(20) NOT NULL CONSTRAINT [DF_ImportReceipt_Status] DEFAULT 'Completed';
                END;

                -- 3. Đảm bảo bảng PromotionOrderTier tồn tại
                IF COL_LENGTH(N'[PromotionInvoice]', N'MinCustomerTotalSpent') IS NULL
                BEGIN
                    ALTER TABLE [PromotionInvoice] ADD [MinCustomerTotalSpent] decimal(18,2) NULL;
                END;

                IF OBJECT_ID(N'[PromotionOrderTier]') IS NULL
                BEGIN
                    CREATE TABLE [PromotionOrderTier] (
                        [PromotionID] int NOT NULL,
                        [MinOrderAmount] decimal(18,2) NOT NULL,
                        [DiscountPercent] decimal(5,2) NOT NULL DEFAULT 0,
                        [DiscountAmount] decimal(18,2) NULL,
                        [MaxDiscountAmount] decimal(18,2) NULL,
                        CONSTRAINT [PK_PromotionOrderTier] PRIMARY KEY ([PromotionID]),
                        CONSTRAINT [FK_PromotionOrderTier_Promotion_PromotionID] FOREIGN KEY ([PromotionID]) REFERENCES [Promotion] ([PromotionID]) ON DELETE CASCADE
                    );
                END;

                -- 4. Bổ sung PromotionType cho Promotion
                IF COL_LENGTH('Promotion', 'PromotionType') IS NULL
                BEGIN
                    ALTER TABLE [Promotion] ADD [PromotionType] varchar(30) NOT NULL DEFAULT 'Invoice';
                END;

                -- Đồng bộ các trạng thái khuyến mãi với chức năng bản nháp và tạm dừng.
                IF EXISTS (
                    SELECT 1
                    FROM sys.check_constraints
                    WHERE [name] = N'CK_Promotion_Status'
                      AND [parent_object_id] = OBJECT_ID(N'[Promotion]')
                      AND [definition] NOT LIKE N'%Draft%'
                )
                BEGIN
                    ALTER TABLE [Promotion] DROP CONSTRAINT [CK_Promotion_Status];
                END;

                IF NOT EXISTS (
                    SELECT 1
                    FROM sys.check_constraints
                    WHERE [name] = N'CK_Promotion_Status'
                      AND [parent_object_id] = OBJECT_ID(N'[Promotion]')
                )
                BEGIN
                    ALTER TABLE [Promotion]
                    ADD CONSTRAINT [CK_Promotion_Status]
                    CHECK ([Status] IN ('Active', 'Inactive', 'Draft'));
                END;

                -- Đồng bộ CK_Promotion_Type để cho phép loại Customer (Voucher khách hàng/tự do) và InvoiceProduct
                IF EXISTS (
                    SELECT 1
                    FROM sys.check_constraints
                    WHERE [name] = N'CK_Promotion_Type'
                      AND [parent_object_id] = OBJECT_ID(N'[Promotion]')
                      AND [definition] NOT LIKE N'%Customer%'
                )
                BEGIN
                    ALTER TABLE [Promotion] DROP CONSTRAINT [CK_Promotion_Type];
                END;

                IF NOT EXISTS (
                    SELECT 1
                    FROM sys.check_constraints
                    WHERE [name] = N'CK_Promotion_Type'
                      AND [parent_object_id] = OBJECT_ID(N'[Promotion]')
                )
                BEGIN
                    ALTER TABLE [Promotion]
                    ADD CONSTRAINT [CK_Promotion_Type]
                    CHECK ([PromotionType] IN ('Product', 'OrderTier', 'Invoice', 'Customer', 'InvoiceProduct'));
                END;

                -- Vá khóa ngoại Orders.PromotionID: trỏ về bảng cha Promotion(PromotionID) thay vì PromotionInvoice
                IF EXISTS (
                    SELECT 1
                    FROM sys.foreign_keys
                    WHERE [name] = N'FK_Orders_PromotionInvoice_PromotionID'
                      AND [parent_object_id] = OBJECT_ID(N'[Orders]')
                )
                BEGIN
                    ALTER TABLE [Orders] DROP CONSTRAINT [FK_Orders_PromotionInvoice_PromotionID];
                END;

                IF NOT EXISTS (
                    SELECT 1
                    FROM sys.foreign_keys fk
                    INNER JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
                    INNER JOIN sys.columns c ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
                    WHERE fk.parent_object_id = OBJECT_ID(N'[Orders]')
                      AND c.name = N'PromotionID'
                      AND fk.referenced_object_id = OBJECT_ID(N'[Promotion]')
                )
                BEGIN
                    ALTER TABLE [Orders]
                    ADD CONSTRAINT [FK_Orders_Promotion_PromotionID]
                    FOREIGN KEY ([PromotionID]) REFERENCES [Promotion] ([PromotionID]) ON DELETE SET NULL;
                END;

                -- Vá ràng buộc UNIQUE (AccountID) trên Customer: thay bằng Filtered Unique Index để cho phép nhiều khách không có tài khoản (NULL)
                IF EXISTS (
                    SELECT 1
                    FROM sys.key_constraints
                    WHERE [name] = N'UQ_Customer_Account'
                      AND [parent_object_id] = OBJECT_ID(N'[Customer]')
                )
                BEGIN
                    ALTER TABLE [Customer] DROP CONSTRAINT [UQ_Customer_Account];
                END;

                IF NOT EXISTS (
                    SELECT 1
                    FROM sys.indexes
                    WHERE [object_id] = OBJECT_ID(N'[Customer]')
                      AND [is_unique] = 1
                      AND [has_filter] = 1
                      AND [filter_definition] LIKE N'%AccountID%'
                )
                BEGIN
                    CREATE UNIQUE INDEX [IX_Customer_AccountID]
                    ON [Customer] ([AccountID])
                    WHERE [AccountID] IS NOT NULL;
                END;

                -- 5. Bổ sung các cột mới cho PromotionInvoice
                IF COL_LENGTH('PromotionInvoice', 'VoucherCode') IS NULL
                BEGIN
                    ALTER TABLE [PromotionInvoice] ADD [VoucherCode] varchar(50) NULL;
                END;

                IF COL_LENGTH('PromotionInvoice', 'DiscountAmount') IS NULL
                BEGIN
                    ALTER TABLE [PromotionInvoice] ADD [DiscountAmount] decimal(18,2) NULL;
                END;

                IF COL_LENGTH('PromotionInvoice', 'UsageLimit') IS NULL
                BEGIN
                    ALTER TABLE [PromotionInvoice] ADD [UsageLimit] int NULL;
                END;

                IF COL_LENGTH('PromotionInvoice', 'UsedCount') IS NULL
                BEGIN
                    ALTER TABLE [PromotionInvoice] ADD [UsedCount] int NOT NULL DEFAULT 0;
                END;

                -- 6. Bổ sung DiscountAmount cho PromotionProduct
                IF COL_LENGTH('PromotionProduct', 'DiscountAmount') IS NULL
                BEGIN
                    ALTER TABLE [PromotionProduct] ADD [DiscountAmount] decimal(18,2) NULL;
                END;

                -- 7. Tách cột LastName và FirstName cho Customer & cho phép FullName NULL
                IF COL_LENGTH('Customer', 'LastName') IS NULL
                BEGIN
                    ALTER TABLE [Customer] ADD [LastName] nvarchar(100) NOT NULL DEFAULT N'';
                END;

                IF COL_LENGTH('Customer', 'FirstName') IS NULL
                BEGIN
                    ALTER TABLE [Customer] ADD [FirstName] nvarchar(50) NOT NULL DEFAULT N'';
                END;

                IF COL_LENGTH('Customer', 'FullName') IS NOT NULL
                BEGIN
                    ALTER TABLE [Customer] ALTER COLUMN [FullName] nvarchar(100) NULL;
                    EXEC sp_executesql N'
                        UPDATE [Customer] 
                        SET [FirstName] = CASE 
                                WHEN CHARINDEX('' '', REVERSE(LTRIM(RTRIM([FullName])))) > 0 
                                THEN REVERSE(SUBSTRING(REVERSE(LTRIM(RTRIM([FullName]))), 1, CHARINDEX('' '', REVERSE(LTRIM(RTRIM([FullName])))) - 1))
                                ELSE LTRIM(RTRIM([FullName]))
                            END,
                            [LastName] = CASE 
                                WHEN CHARINDEX('' '', REVERSE(LTRIM(RTRIM([FullName])))) > 0 
                                THEN LTRIM(RTRIM(SUBSTRING([FullName], 1, LEN([FullName]) - CHARINDEX('' '', REVERSE(LTRIM(RTRIM([FullName])))))))
                                ELSE N''''
                            END
                        WHERE ([FirstName] IS NULL OR [FirstName] = N'''') AND [FullName] IS NOT NULL AND LTRIM(RTRIM([FullName])) <> N'''';
                    ';
                END;

                -- 8. Chuyển khóa ngoại FK Promotion của Orders sang bảng Promotion
                IF EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Orders_PromotionInvoice')
                BEGIN
                    ALTER TABLE [Orders] DROP CONSTRAINT [FK_Orders_PromotionInvoice];
                END;

                IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Orders_Promotion')
                BEGIN
                    ALTER TABLE [Orders] ADD CONSTRAINT [FK_Orders_Promotion] FOREIGN KEY ([PromotionID]) REFERENCES [Promotion] ([PromotionID]) ON DELETE SET NULL;
                END;

                IF OBJECT_ID(N'[CK_Orders_Status]', N'C') IS NOT NULL
                BEGIN
                    ALTER TABLE [Orders] DROP CONSTRAINT [CK_Orders_Status];
                END;
                ALTER TABLE [Orders] ADD CONSTRAINT [CK_Orders_Status]
                    CHECK ([Status] IN ('Pending', 'Confirmed', 'InProgress', 'Shipping', 'Delivered', 'Completed', 'Cancelled'));

                -- Đồng bộ đơn hàng đang ở trạng thái Shipping cũ sang Delivered để khách có thể bấm Đã nhận đơn
                UPDATE [Orders] SET [Status] = 'Delivered' WHERE [Status] = 'Shipping';

                -- Gỡ bỏ tài khoản mẫu shipperbakery và chuyển các tài khoản Role='Shipper' (nếu có) về 'Employee' trước khi cập nhật CK_Account_Role
                IF OBJECT_ID(N'[CK_Account_Role]', N'C') IS NOT NULL
                BEGIN
                    ALTER TABLE [Account] DROP CONSTRAINT [CK_Account_Role];
                END;

                UPDATE o
                SET o.[EmployeeID] = NULL
                FROM [Orders] o
                INNER JOIN [Employee] e ON e.[EmployeeID] = o.[EmployeeID]
                INNER JOIN [Account] a ON a.[AccountID] = e.[AccountID]
                WHERE a.[Username] = 'shipperbakery';

                DELETE e
                FROM [Employee] e
                INNER JOIN [Account] a ON a.[AccountID] = e.[AccountID]
                WHERE a.[Username] = 'shipperbakery'
                  AND NOT EXISTS (SELECT 1 FROM [ImportReceipt] ir WHERE ir.[EmployeeID] = e.[EmployeeID]);

                DELETE FROM [Account]
                WHERE [Username] = 'shipperbakery'
                  AND NOT EXISTS (SELECT 1 FROM [Employee] e WHERE e.[AccountID] = [Account].[AccountID]);

                UPDATE [Account] SET [Role] = 'Employee' WHERE [Role] = 'Shipper';
                UPDATE [Employee] SET [Position] = N'Nhân viên' WHERE [Position] = N'Giao hàng';

                ALTER TABLE [Account] ADD CONSTRAINT [CK_Account_Role]
                    CHECK ([Role] IN ('Admin', 'Employee', 'Customer'));

                -- 9. Bảng PromotionVoucher (1 Chương trình khuyến mãi có nhiều Voucher con) & cột Orders.VoucherID
                IF OBJECT_ID(N'[PromotionVoucher]', N'U') IS NULL
                BEGIN
                    CREATE TABLE [PromotionVoucher] (
                        [VoucherID] int IDENTITY(1,1) NOT NULL,
                        [PromotionID] int NOT NULL,
                        [VoucherCode] varchar(50) NOT NULL,
                        [VoucherName] nvarchar(200) NOT NULL,
                        [VoucherType] varchar(30) NOT NULL CONSTRAINT [DF_PromotionVoucher_VoucherType] DEFAULT 'Invoice',
                        [MinOrderAmount] decimal(18,2) NOT NULL CONSTRAINT [DF_PromotionVoucher_MinOrderAmount] DEFAULT 0,
                        [DiscountPercent] decimal(5,2) NOT NULL CONSTRAINT [DF_PromotionVoucher_DiscountPercent] DEFAULT 0,
                        [DiscountAmount] decimal(18,2) NULL,
                        [MaxDiscountAmount] decimal(18,2) NULL,
                        [MinCustomerTotalSpent] decimal(18,2) NULL,
                        [UsageLimit] int NULL,
                        [UsedCount] int NOT NULL CONSTRAINT [DF_PromotionVoucher_UsedCount] DEFAULT 0,
                        [Status] varchar(20) NOT NULL CONSTRAINT [DF_PromotionVoucher_Status] DEFAULT 'Active',
                        CONSTRAINT [PK_PromotionVoucher] PRIMARY KEY ([VoucherID]),
                        CONSTRAINT [UQ_PromotionVoucher_VoucherCode] UNIQUE ([VoucherCode]),
                        CONSTRAINT [FK_PromotionVoucher_Promotion_PromotionID] FOREIGN KEY ([PromotionID]) REFERENCES [Promotion] ([PromotionID]) ON DELETE CASCADE
                    );
                END;

                IF COL_LENGTH(N'[Orders]', N'VoucherID') IS NULL
                BEGIN
                    ALTER TABLE [Orders] ADD [VoucherID] int NULL;
                END;

                IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE [name] = N'FK_Orders_PromotionVoucher_VoucherID')
                BEGIN
                    ALTER TABLE [Orders]
                    ADD CONSTRAINT [FK_Orders_PromotionVoucher_VoucherID]
                    FOREIGN KEY ([VoucherID]) REFERENCES [PromotionVoucher] ([VoucherID]) ON DELETE NO ACTION;
                END;

                -- Di trú tự động các dữ liệu PromotionInvoice cũ sang PromotionVoucher (không mất dữ liệu cũ)
                IF OBJECT_ID(N'[PromotionInvoice]', N'U') IS NOT NULL
                BEGIN
                    INSERT INTO [PromotionVoucher] (
                        [PromotionID], [VoucherCode], [VoucherName], [VoucherType],
                        [MinOrderAmount], [DiscountPercent], [DiscountAmount], [MaxDiscountAmount],
                        [MinCustomerTotalSpent], [UsageLimit], [UsedCount], [Status]
                    )
                    SELECT
                        pi.[PromotionID],
                        COALESCE(NULLIF(LTRIM(RTRIM(pi.[VoucherCode])), ''), p.[PromotionCode]),
                        p.[PromotionName],
                        CASE WHEN p.[PromotionType] = 'Customer' OR ISNULL(pi.[MinCustomerTotalSpent], 0) > 0 THEN 'Customer' ELSE 'Invoice' END,
                        pi.[MinOrderAmount],
                        pi.[DiscountPercent],
                        pi.[DiscountAmount],
                        pi.[MaxDiscountAmount],
                        pi.[MinCustomerTotalSpent],
                        pi.[UsageLimit],
                        pi.[UsedCount],
                        CASE WHEN p.[Status] = 'Active' THEN 'Active' ELSE 'Inactive' END
                    FROM [PromotionInvoice] pi
                    INNER JOIN [Promotion] p ON p.[PromotionID] = pi.[PromotionID]
                    WHERE NOT EXISTS (
                        SELECT 1 FROM [PromotionVoucher] pv
                        WHERE pv.[PromotionID] = pi.[PromotionID]
                           OR pv.[VoucherCode] = COALESCE(NULLIF(LTRIM(RTRIM(pi.[VoucherCode])), ''), p.[PromotionCode])
                    );

                    -- Gán Orders.VoucherID cho các đơn cũ đã dùng PromotionInvoice
                    UPDATE o
                    SET o.[VoucherID] = pv.[VoucherID]
                    FROM [Orders] o
                    INNER JOIN [PromotionVoucher] pv ON pv.[PromotionID] = o.[PromotionID]
                    WHERE o.[VoucherID] IS NULL
                      AND o.[PromotionID] IS NOT NULL;
                END;

                -- Di trú tự động các dữ liệu PromotionOrderTier cũ (TIER300K, TIER500K, TIER800K...) sang PromotionVoucher
                IF OBJECT_ID(N'[PromotionOrderTier]', N'U') IS NOT NULL
                BEGIN
                    INSERT INTO [PromotionVoucher] (
                        [PromotionID], [VoucherCode], [VoucherName], [VoucherType],
                        [MinOrderAmount], [DiscountPercent], [DiscountAmount], [MaxDiscountAmount],
                        [MinCustomerTotalSpent], [UsageLimit], [UsedCount], [Status]
                    )
                    SELECT
                        pt.[PromotionID],
                        p.[PromotionCode],
                        p.[PromotionName],
                        'Invoice',
                        pt.[MinOrderAmount],
                        pt.[DiscountPercent],
                        pt.[DiscountAmount],
                        pt.[MaxDiscountAmount],
                        NULL,
                        NULL,
                        0,
                        CASE WHEN p.[Status] = 'Active' THEN 'Active' ELSE 'Inactive' END
                    FROM [PromotionOrderTier] pt
                    INNER JOIN [Promotion] p ON p.[PromotionID] = pt.[PromotionID]
                    WHERE NOT EXISTS (
                        SELECT 1 FROM [PromotionVoucher] pv
                        WHERE pv.[PromotionID] = pt.[PromotionID]
                           OR pv.[VoucherCode] = p.[PromotionCode]
                    );
                END;
            ");
        }
        catch { }
    }

    public static async Task SeedAsync(BakeryDbContext context)
    {
        // Tự động đảm bảo schema DB đầy đủ các cột mới trước khi truy vấn bất kỳ bảng nào
        await EnsureDatabaseSchemaAsync(context);

        // 1. Seed Accounts & Roles if empty
        if (!await context.Accounts.AnyAsync())
        {
            var adminAccount = new Account
            {
                Username = "admin",
                Password = BCrypt.Net.BCrypt.HashPassword("admin123"),
                Role = AccountRole.Admin,
                Status = AccountStatus.Active
            };

            var chefAccount = new Account
            {
                Username = "chefbakery",
                Password = BCrypt.Net.BCrypt.HashPassword("staff123"),
                Role = AccountRole.Employee,
                Status = AccountStatus.Active
            };

            var staffAccount = new Account
            {
                Username = "staffbakery",
                Password = BCrypt.Net.BCrypt.HashPassword("staff123"),
                Role = AccountRole.Employee,
                Status = AccountStatus.Active
            };

            var customerAccount1 = new Account
            {
                Username = "hoanganh",
                Password = BCrypt.Net.BCrypt.HashPassword("customer123"),
                Role = AccountRole.Customer,
                Status = AccountStatus.Active
            };

            var customerAccount2 = new Account
            {
                Username = "thuha",
                Password = BCrypt.Net.BCrypt.HashPassword("customer123"),
                Role = AccountRole.Customer,
                Status = AccountStatus.Active
            };

            context.Accounts.AddRange(adminAccount, chefAccount, staffAccount, customerAccount1, customerAccount2);
            await context.SaveChangesAsync();

            // 2. Seed Employees
            var chef = new Employee
            {
                AccountID = chefAccount.AccountID,
                FullName = "Nguyễn Văn Bách",
                Phone = "0908123456",
                Position = "Nhân viên"
            };

            var staff = new Employee
            {
                AccountID = staffAccount.AccountID,
                FullName = "Lê Thị Mai",
                Phone = "0908654321",
                Position = "Nhân viên"
            };

            context.Employees.AddRange(chef, staff);

            // 3. Seed Customers
            var cust1 = new Customer
            {
                AccountID = customerAccount1.AccountID,
                LastName = "Nguyễn Hoàng",
                FirstName = "Anh",
                Phone = "0912345678",
                Address = "123 Lê Lợi, Phường Bến Thành, Quận 1, TP.HCM"
            };

            var cust2 = new Customer
            {
                AccountID = customerAccount2.AccountID,
                LastName = "Trần Thị Thu",
                FirstName = "Hà",
                Phone = "0934567890",
                Address = "456 Nguyễn Huệ, Phường Bến Nghé, Quận 1, TP.HCM"
            };

            var cust3 = new Customer
            {
                AccountID = null,
                LastName = "Lê Tuấn",
                FirstName = "Kiệt",
                Phone = "0977889900",
                Address = "789 Võ Văn Ngân, TP. Thủ Đức, TP.HCM"
            };

            var custWalkIn = new Customer
            {
                AccountID = null, // Khách vãng lai mua tại quầy không có tài khoản
                LastName = "Khách",
                FirstName = "vãng lai",
                Phone = null,
                Address = "Mua trực tiếp tại tiệm bánh"
            };

            context.Customers.AddRange(cust1, cust2, cust3, custWalkIn);
            await context.SaveChangesAsync();
        }
        else
        {
            // Tự động nâng cấp tài khoản cũ (nếu có mật khẩu chưa hash) sang chuẩn BCrypt
            var existingAccounts = await context.Accounts.ToListAsync();
            bool hasMigration = false;
            foreach (var acc in existingAccounts)
            {
                if (!acc.Password.StartsWith("$2a$") && !acc.Password.StartsWith("$2b$") && !acc.Password.StartsWith("$2y$"))
                {
                    if (acc.Username == "admin") acc.Password = BCrypt.Net.BCrypt.HashPassword("admin123");
                    else if (acc.Username is "chefbakery" or "staffbakery" or "shipperbakery") acc.Password = BCrypt.Net.BCrypt.HashPassword("staff123");
                    else acc.Password = BCrypt.Net.BCrypt.HashPassword("customer123");
                    hasMigration = true;
                }
            }
            if (hasMigration)
            {
                await context.SaveChangesAsync();
            }
        }

        var adminAccountsWithoutEmployee = await context.Accounts
            .Where(account => account.Role == AccountRole.Admin &&
                !context.Employees.Any(employee => employee.AccountID == account.AccountID))
            .ToListAsync();
        foreach (var account in adminAccountsWithoutEmployee)
        {
            context.Employees.Add(new Employee
            {
                AccountID = account.AccountID,
                FullName = account.Username == "admin" ? "Quản trị viên" : account.Username,
                Position = "Quản lý"
            });
        }

        if (adminAccountsWithoutEmployee.Count > 0)
            await context.SaveChangesAsync();

        // 4. Seed Categories if empty
        if (!await context.Categories.AnyAsync())
        {
            var catCake = new Category { CategoryName = "Bánh kem sinh nhật" };
            var catPastry = new Category { CategoryName = "Bánh ngọt & Mousse" };
            var catBread = new Category { CategoryName = "Bánh mì & Croissant" };

            context.Categories.AddRange(catCake, catPastry, catBread);
            await context.SaveChangesAsync();

            // 5. Seed Products
            var products = new List<Product>
            {
                new Product
                {
                    CategoryID = catPastry.CategoryID,
                    ProductName = "Bánh Tiramisu Ý Hoàng Gia",
                    Description = "Lớp bánh cà phê Mascarpone Ý thơm ngậy, rắc bột cacao nguyên chất cao cấp.",
                    Price = 350000m,
                    Quantity = 45,
                    ImageURL = "/assets/images/products/tiramisu.jpg",
                    IsActive = true
                },
                new Product
                {
                    CategoryID = catBread.CategoryID,
                    ProductName = "Set Croissant Bơ Pháp (Hộp 6)",
                    Description = "Bánh sừng bò nướng giòn xốp nhiều lớp với bơ sữa thượng hạng vùng Normandie.",
                    Price = 180000m,
                    Quantity = 60,
                    ImageURL = "/assets/images/products/croissant.jpg",
                    IsActive = true
                },
                new Product
                {
                    CategoryID = catCake.CategoryID,
                    ProductName = "Bánh Kem Bắp Phô Mai 24cm",
                    Description = "Cốt bánh bông lan vani mềm mịn, kem sữa tươi ngọt thanh xen kẽ hạt bắp ngọt và phô mai nướng.",
                    Price = 420000m,
                    Quantity = 20,
                    ImageURL = "/assets/images/products/corn-cake.jpg",
                    IsActive = true
                },
                new Product
                {
                    CategoryID = catPastry.CategoryID,
                    ProductName = "Bánh Mousse Dâu Tây Nhật Bản",
                    Description = "Mousse dâu tây Đà Lạt tươi mát kết hợp thạch hoa hồng ngọt dịu và sốt dâu tươi.",
                    Price = 290000m,
                    Quantity = 30,
                    ImageURL = "/assets/images/products/mousse.jpg",
                    IsActive = true
                },
                new Product
                {
                    CategoryID = catBread.CategoryID,
                    ProductName = "Bánh Mì Hoa Cúc Brioche",
                    Description = "Bánh mì bơ Brioche Pháp thơm hương hoa cúc tự nhiên, mềm dẻo từng thớ bánh.",
                    Price = 120000m,
                    Quantity = 40,
                    ImageURL = "/assets/images/products/brioche.jpg",
                    IsActive = true
                },
                new Product
                {
                    CategoryID = catCake.CategoryID,
                    ProductName = "Bánh Black Forest Cherry Rừng",
                    Description = "Hương vị sô cô la đen Bỉ đậm đà hòa quyện cùng quả anh đào chua ngọt và rượu Kirsch.",
                    Price = 480000m,
                    Quantity = 15,
                    ImageURL = "/assets/images/products/black-forest.jpg",
                    IsActive = true
                }
            };

            context.Products.AddRange(products);
            await context.SaveChangesAsync();
        }

        // 6. Seed Promotions if empty
        if (!await context.Promotions.AnyAsync())
        {
            var promo1 = new Promotion
            {
                PromotionCode = "BAKERY2026",
                PromotionName = "Khai trương đầu năm mới 2026",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-30),
                EndDate = DateTime.Today.AddDays(60),
                Description = "Mã voucher giảm 10% cho toàn bộ hóa đơn từ 200.000đ",
                Status = PromotionStatus.Active
            };

            var promo2 = new Promotion
            {
                PromotionCode = "SWEETLOVE",
                PromotionName = "Tín Đồ Bánh Ngọt & Mousse",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-10),
                EndDate = DateTime.Today.AddDays(90),
                Description = "Mã voucher giảm 15% cho đơn hàng từ 300.000đ",
                Status = PromotionStatus.Inactive
            };

            var promo3 = new Promotion
            {
                PromotionCode = "TIEMBANH20",
                PromotionName = "Tiệc Sinh Nhật & Sự Kiện",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-10),
                EndDate = DateTime.Today.AddDays(120),
                Description = "Mã voucher giảm 20% cho đơn bánh từ 500.000đ",
                Status = PromotionStatus.Inactive
            };

            var promo4 = new Promotion
            {
                PromotionCode = "BANHTUOI8",
                PromotionName = "Bánh Tươi Mỗi Ngày",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-15),
                EndDate = DateTime.Today.AddDays(180),
                Description = "Mã voucher giảm 8% cho mọi đơn hàng từ 100.000đ",
                Status = PromotionStatus.Inactive
            };

            // Loại 2: Khuyến mãi theo mức tiền hóa đơn đạt được (Tự động)
            var promoOrderTier = new Promotion
            {
                PromotionCode = "TIER300K",
                PromotionName = "Ưu đãi tự động hóa đơn lớn trên 300K",
                PromotionType = PromotionType.OrderTier,
                StartDate = DateTime.Today.AddDays(-30),
                EndDate = DateTime.Today.AddDays(90),
                Description = "Hóa đơn đạt từ 300.000đ trở lên tự động giảm 10% (tối đa 50.000đ)",
                Status = PromotionStatus.Inactive
            };

            // Loại 1: Khuyến mãi trực tiếp theo sản phẩm
            var promoProduct = new Promotion
            {
                PromotionCode = "SALE_TIRAMISU",
                PromotionName = "Flash Sale Giảm 15% Bánh Tiramisu Ý",
                PromotionType = PromotionType.Product,
                StartDate = DateTime.Today.AddDays(-15),
                EndDate = DateTime.Today.AddDays(45),
                Description = "Giảm trực tiếp 15% khi mua bánh Tiramisu Ý Hoàng Gia",
                Status = PromotionStatus.Active
            };

            context.Promotions.AddRange(promo1, promo2, promo3, promo4, promoOrderTier, promoProduct);
            await context.SaveChangesAsync();

            // 6.1 Seed PromotionInvoice (Loại 3: Mã Voucher hóa đơn)
            context.PromotionInvoices.AddRange(
                new PromotionInvoice
                {
                    PromotionID = promo1.PromotionID,
                    VoucherCode = promo1.PromotionCode,
                    MinOrderAmount = 200000m,
                    DiscountPercent = 10m,
                    MaxDiscountAmount = 100000m,
                    UsageLimit = 200,
                    UsedCount = 12
                },
                new PromotionInvoice
                {
                    PromotionID = promo2.PromotionID,
                    VoucherCode = promo2.PromotionCode,
                    MinOrderAmount = 300000m,
                    DiscountPercent = 15m,
                    MaxDiscountAmount = 60000m,
                    UsageLimit = 150,
                    UsedCount = 8
                },
                new PromotionInvoice
                {
                    PromotionID = promo3.PromotionID,
                    VoucherCode = promo3.PromotionCode,
                    MinOrderAmount = 500000m,
                    DiscountPercent = 20m,
                    MaxDiscountAmount = 150000m,
                    UsageLimit = 100,
                    UsedCount = 5
                },
                new PromotionInvoice
                {
                    PromotionID = promo4.PromotionID,
                    VoucherCode = promo4.PromotionCode,
                    MinOrderAmount = 100000m,
                    DiscountPercent = 8m,
                    MaxDiscountAmount = 30000m,
                    UsageLimit = 300,
                    UsedCount = 20
                }
            );

            // 6.2 Seed PromotionOrderTier (Loại 2: Hóa đơn đạt mức tiền)
            context.PromotionOrderTiers.Add(
                new PromotionOrderTier
                {
                    PromotionID = promoOrderTier.PromotionID,
                    MinOrderAmount = 300000m,
                    DiscountPercent = 10m,
                    MaxDiscountAmount = 50000m
                }
            );

            // 6.3 Seed PromotionProduct (Loại 1: Theo món bánh)
            var firstProduct = await context.Products.FirstOrDefaultAsync();
            if (firstProduct != null)
            {
                context.PromotionProducts.Add(
                    new PromotionProduct
                    {
                        PromotionID = promoProduct.PromotionID,
                        ProductID = firstProduct.ProductID,
                        DiscountPercent = 15m,
                        MaxDiscountAmount = 60000m
                    }
                );
            }

            await context.SaveChangesAsync();
        }
        else
        {
            // Bổ sung các mã voucher hóa đơn (SWEETLOVE, TIEMBANH20, BANHTUOI8) nếu DB cũ chỉ mới có BAKERY2026
            var vouchersToSeed = new (string Code, string Name, string Desc, int StartOffset, int EndOffset, decimal MinAmount, decimal DiscountPct, decimal MaxDiscount, int Limit, int Used)[]
            {
                ("SWEETLOVE", "Tín Đồ Bánh Ngọt & Mousse", "Mã voucher giảm 15% cho đơn hàng từ 300.000đ", -10, 90, 300000m, 15m, 60000m, 150, 8),
                ("TIEMBANH20", "Tiệc Sinh Nhật & Sự Kiện", "Mã voucher giảm 20% cho đơn bánh từ 500.000đ", -10, 120, 500000m, 20m, 150000m, 100, 5),
                ("BANHTUOI8", "Bánh Tươi Mỗi Ngày", "Mã voucher giảm 8% cho mọi đơn hàng từ 100.000đ", -15, 180, 100000m, 8m, 30000m, 300, 20)
            };

            foreach (var v in vouchersToSeed)
            {
                var existingPromo = await context.Promotions
                    .Include(p => p.PromotionInvoice)
                    .FirstOrDefaultAsync(p => p.PromotionCode == v.Code);

                if (existingPromo == null)
                {
                    existingPromo = new Promotion
                    {
                        PromotionCode = v.Code,
                        PromotionName = v.Name,
                        PromotionType = PromotionType.Invoice,
                        StartDate = DateTime.Today.AddDays(v.StartOffset),
                        EndDate = DateTime.Today.AddDays(v.EndOffset),
                        Description = v.Desc,
                        Status = PromotionStatus.Inactive
                    };
                    context.Promotions.Add(existingPromo);
                    await context.SaveChangesAsync();
                }

                if (existingPromo.PromotionInvoice == null)
                {
                    context.PromotionInvoices.Add(new PromotionInvoice
                    {
                        PromotionID = existingPromo.PromotionID,
                        VoucherCode = existingPromo.PromotionCode,
                        MinOrderAmount = v.MinAmount,
                        DiscountPercent = v.DiscountPct,
                        MaxDiscountAmount = v.MaxDiscount,
                        UsageLimit = v.Limit,
                        UsedCount = v.Used
                    });
                    await context.SaveChangesAsync();
                }
            }

            // Đồng bộ VoucherCode cho BAKERY2026 nếu đang trống
            var bakery2026 = await context.Promotions
                .Include(p => p.PromotionInvoice)
                .FirstOrDefaultAsync(p => p.PromotionCode == "BAKERY2026");
            if (bakery2026?.PromotionInvoice != null && string.IsNullOrWhiteSpace(bakery2026.PromotionInvoice.VoucherCode))
            {
                bakery2026.PromotionInvoice.VoucherCode = bakery2026.PromotionCode;
                await context.SaveChangesAsync();
            }

            // Bổ sung dữ liệu mẫu cho PromotionOrderTier và PromotionProduct nếu DB cũ chưa có
            if (!await context.PromotionOrderTiers.AnyAsync())
            {
                var existingTierPromo = await context.Promotions.FirstOrDefaultAsync(p => p.PromotionCode == "TIER300K");
                if (existingTierPromo == null)
                {
                    existingTierPromo = new Promotion
                    {
                        PromotionCode = "TIER300K",
                        PromotionName = "Ưu đãi tự động hóa đơn lớn trên 300K",
                        PromotionType = PromotionType.OrderTier,
                        StartDate = DateTime.Today.AddDays(-30),
                        EndDate = DateTime.Today.AddDays(90),
                        Description = "Hóa đơn đạt từ 300.000đ trở lên tự động giảm 10% (tối đa 50.000đ)",
                        Status = PromotionStatus.Inactive
                    };
                    context.Promotions.Add(existingTierPromo);
                    await context.SaveChangesAsync();
                }

                context.PromotionOrderTiers.Add(new PromotionOrderTier
                {
                    PromotionID = existingTierPromo.PromotionID,
                    MinOrderAmount = 300000m,
                    DiscountPercent = 10m,
                    MaxDiscountAmount = 50000m
                });
                await context.SaveChangesAsync();
            }

            if (!await context.PromotionProducts.AnyAsync())
            {
                var firstProduct = await context.Products.FirstOrDefaultAsync();
                if (firstProduct != null)
                {
                    var existingProdPromo = await context.Promotions.FirstOrDefaultAsync(p => p.PromotionCode == "SALE_TIRAMISU");
                    if (existingProdPromo == null)
                    {
                        existingProdPromo = new Promotion
                        {
                            PromotionCode = "SALE_TIRAMISU",
                            PromotionName = "Flash Sale Giảm 15% Bánh Tiramisu Ý",
                            PromotionType = PromotionType.Product,
                            StartDate = DateTime.Today.AddDays(-15),
                            EndDate = DateTime.Today.AddDays(45),
                            Description = "Giảm trực tiếp 15% khi mua bánh Tiramisu Ý Hoàng Gia",
                            Status = PromotionStatus.Inactive
                        };
                        context.Promotions.Add(existingProdPromo);
                        await context.SaveChangesAsync();
                    }

                    context.PromotionProducts.Add(new PromotionProduct
                    {
                        PromotionID = existingProdPromo.PromotionID,
                        ProductID = firstProduct.ProductID,
                        DiscountPercent = 15m,
                        MaxDiscountAmount = 60000m
                    });
                    await context.SaveChangesAsync();
                }
            }
        }

        // 7. Seed Orders & OrderDetails if empty
        if (!await context.Orders.AnyAsync())
        {
            var customer = await context.Customers.FirstOrDefaultAsync();
            var employee = await context.Employees.FirstOrDefaultAsync();
            var products = await context.Products.ToListAsync();

            if (customer != null && products.Count >= 4)
            {
                // Order 1: Đã hoàn tất hôm nay
                var order1 = new Order
                {
                    CustomerID = customer.CustomerID,
                    EmployeeID = employee?.EmployeeID,
                    OrderDate = DateTime.Now.AddHours(-3),
                    TotalAmount = 700000m,
                    DiscountAmount = 70000m,
                    FinalAmount = 630000m,
                    ReceiverName = customer.FullName,
                    ReceiverPhone = customer.Phone,
                    ShippingAddress = customer.Address,
                    Note = "Ghi chữ: Chúc mừng sinh nhật Hoàng Anh 24 tuổi",
                    PaymentMethod = PaymentMethod.BankTransfer,
                    PaymentStatus = PaymentStatus.Paid,
                    Status = OrderStatus.Completed
                };

                order1.OrderDetails.Add(new OrderDetail
                {
                    ProductID = products[0].ProductID, // Tiramisu
                    Quantity = 2,
                    UnitPrice = products[0].Price,
                    DiscountAmount = 70000m,
                    SubTotal = 630000m
                });

                // Order 2: Đang nướng lò hôm nay
                var order2 = new Order
                {
                    CustomerID = customer.CustomerID,
                    EmployeeID = employee?.EmployeeID,
                    OrderDate = DateTime.Now.AddHours(-1),
                    TotalAmount = 540000m,
                    DiscountAmount = 0m,
                    FinalAmount = 540000m,
                    ReceiverName = "Trần Thị Thu Hà",
                    ReceiverPhone = "0934567890",
                    ShippingAddress = "456 Nguyễn Huệ, Quận 1",
                    Note = "Giao lúc 16:00 chiều nay, kèm nến số 25",
                    PaymentMethod = PaymentMethod.COD,
                    PaymentStatus = PaymentStatus.Unpaid,
                    Status = OrderStatus.Confirmed
                };

                order2.OrderDetails.Add(new OrderDetail
                {
                    ProductID = products[1].ProductID, // Croissant
                    Quantity = 3,
                    UnitPrice = products[1].Price,
                    DiscountAmount = 0m,
                    SubTotal = 540000m
                });

                // Order 3: Đang giao / Chờ khách nhận
                var order3 = new Order
                {
                    CustomerID = customer.CustomerID,
                    EmployeeID = employee?.EmployeeID,
                    OrderDate = DateTime.Now.AddMinutes(-40),
                    TotalAmount = 420000m,
                    DiscountAmount = 0m,
                    FinalAmount = 420000m,
                    ReceiverName = "Lê Tuấn Kiệt",
                    ReceiverPhone = "0977889900",
                    ShippingAddress = "789 Võ Văn Ngân, Thủ Đức",
                    Note = "Bánh kem bắp giữ lạnh cẩn thận khi giao",
                    PaymentMethod = PaymentMethod.VNPAY,
                    PaymentStatus = PaymentStatus.Paid,
                    Status = OrderStatus.Delivered
                };

                order3.OrderDetails.Add(new OrderDetail
                {
                    ProductID = products[2].ProductID, // Bánh kem bắp
                    Quantity = 1,
                    UnitPrice = products[2].Price,
                    DiscountAmount = 0m,
                    SubTotal = 420000m
                });

                // Order 4: Đơn mới đặt chờ duyệt
                var order4 = new Order
                {
                    CustomerID = customer.CustomerID,
                    EmployeeID = null,
                    OrderDate = DateTime.Now.AddMinutes(-10),
                    TotalAmount = 580000m,
                    DiscountAmount = 0m,
                    FinalAmount = 580000m,
                    ReceiverName = "Nguyễn Hoàng Anh",
                    ReceiverPhone = "0912345678",
                    ShippingAddress = customer.Address,
                    Note = "2 hộp Mousse dâu tây",
                    PaymentMethod = PaymentMethod.COD,
                    PaymentStatus = PaymentStatus.Unpaid,
                    Status = OrderStatus.Pending
                };

                order4.OrderDetails.Add(new OrderDetail
                {
                    ProductID = products[3].ProductID, // Mousse
                    Quantity = 2,
                    UnitPrice = products[3].Price,
                    DiscountAmount = 0m,
                    SubTotal = 580000m
                });

                context.Orders.AddRange(order1, order2, order3, order4);
                await context.SaveChangesAsync();
            }
        }

        // 8. Seed Suppliers and ImportReceipts if empty
        var supplierNamesChanged = false;
        var supplierNameUpdates = new Dictionary<string, string>
        {
            ["Công ty TNHH Tân Nhất Hương (Bột mì & Bơ)"] = "Công ty TNHH Tân Nhất Hương",
            ["Công ty Cổ phần Sữa Puratos Grand-Place"] = "Công ty TNHH Puratos Grand-Place Việt Nam",
            ["Công ty TNHH Fonterra Brands (Sữa New Zealand)"] = "Công ty TNHH Fonterra Brands (Việt Nam)"
        };

        var existingSuppliers = await context.Suppliers.ToListAsync();
        foreach (var supplier in existingSuppliers)
        {
            if (supplierNameUpdates.TryGetValue(supplier.SupplierName, out var updatedName))
            {
                supplier.SupplierName = updatedName;
                supplierNamesChanged = true;
            }
        }

        if (supplierNamesChanged)
            await context.SaveChangesAsync();

        if (!await context.Suppliers.AnyAsync())
        {
            var sup1 = new Supplier
            {
                SupplierName = "Công ty TNHH Tân Nhất Hương",
                Phone = "02838123456",
                Address = "KCN Tân Bình, Tây Thạnh, Tân Phú, TP.HCM"
            };
            var sup2 = new Supplier
            {
                SupplierName = "Công ty TNHH Puratos Grand-Place Việt Nam",
                Phone = "02743789123",
                Address = "KCN VSIP 1, Thuận An, Bình Dương"
            };
            var sup3 = new Supplier
            {
                SupplierName = "Công ty TNHH Fonterra Brands (Việt Nam)",
                Phone = "02839456789",
                Address = "39 Lê Duẩn, Quận 1, TP.HCM"
            };

            context.Suppliers.AddRange(sup1, sup2, sup3);
            await context.SaveChangesAsync();

            var chefEmployee = await context.Employees.FirstOrDefaultAsync();
            var allProducts = await context.Products.ToListAsync();

            if (chefEmployee != null && allProducts.Any())
            {
                var receipt1 = new ImportReceipt
                {
                    SupplierID = sup1.SupplierID,
                    EmployeeID = chefEmployee.EmployeeID,
                    ReceiptDate = DateTime.Today.AddDays(-12),
                    Note = "Nhập nguyên liệu bột làm bánh và bơ lạt đầu tháng",
                    TotalAmount = 3500000m,
                    Status = ImportReceiptStatus.Completed
                };
                receipt1.ImportReceiptDetails.Add(new ImportReceiptDetail
                {
                    ProductID = allProducts[0].ProductID,
                    Quantity = 20,
                    UnitPrice = 100000m,
                    SubTotal = 2000000m
                });
                if (allProducts.Count > 1)
                {
                    receipt1.ImportReceiptDetails.Add(new ImportReceiptDetail
                    {
                        ProductID = allProducts[1].ProductID,
                        Quantity = 25,
                        UnitPrice = 60000m,
                        SubTotal = 1500000m
                    });
                }

                var receipt2 = new ImportReceipt
                {
                    SupplierID = sup2.SupplierID,
                    EmployeeID = chefEmployee.EmployeeID,
                    ReceiptDate = DateTime.Today.AddDays(-3),
                    Note = "Nhập chocolate Bỉ và nguyên liệu làm bánh mousse",
                    TotalAmount = 2800000m,
                    Status = ImportReceiptStatus.Completed
                };
                if (allProducts.Count > 2)
                {
                    receipt2.ImportReceiptDetails.Add(new ImportReceiptDetail
                    {
                        ProductID = allProducts[2].ProductID,
                        Quantity = 15,
                        UnitPrice = 120000m,
                        SubTotal = 1800000m
                    });
                }
                if (allProducts.Count > 3)
                {
                    receipt2.ImportReceiptDetails.Add(new ImportReceiptDetail
                    {
                        ProductID = allProducts[3].ProductID,
                        Quantity = 10,
                        UnitPrice = 100000m,
                        SubTotal = 1000000m
                    });
                }

                context.ImportReceipts.AddRange(receipt1, receipt2);
                await context.SaveChangesAsync();
            }
        }

        // 9. Bổ sung dữ liệu mẫu mở rộng theo chuẩn (20 dòng bảng chính / 10 dòng bảng danh mục & vận hành)
        await SeedExtendedSampleDataAsync(context);
    }

    private static async Task SeedExtendedSampleDataAsync(BakeryDbContext context)
    {
        var now = DateTime.Now;
        var today = DateTime.Today;

        // 9.1 Bổ sung Nhân sự (Employee + Account) đạt tối thiểu 10 nhân sự
        var existingEmployeeCount = await context.Employees.CountAsync();
        if (existingEmployeeCount < 10)
        {
            var existingUsernames = new HashSet<string>(
                await context.Accounts.Select(a => a.Username).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            var staffTemplates = new (string Username, string Password, string Role, string Status, string FullName, string Phone, string Position)[]
            {
                ("manager02", "admin123", AccountRole.Admin, AccountStatus.Active, "Trần Minh Quân", "0909111222", "Quản lý"),
                ("staff02", "staff123", AccountRole.Employee, AccountStatus.Active, "Phạm Thu Thảo", "0909222333", "Nhân viên"),
                ("staff03", "staff123", AccountRole.Employee, AccountStatus.Active, "Nguyễn Đức Huy", "0909333444", "Nhân viên"),
                ("staff04", "staff123", AccountRole.Employee, AccountStatus.Active, "Võ Ngọc Anh", "0909444555", "Nhân viên"),
                ("staff05", "staff123", AccountRole.Employee, AccountStatus.Active, "Đặng Quốc Bảo", "0909555666", "Nhân viên"),
                ("staff06", "staff123", AccountRole.Employee, AccountStatus.Active, "Hoàng Mỹ Duyên", "0909666777", "Nhân viên"),
                ("staff07", "staff123", AccountRole.Employee, AccountStatus.Inactive, "Bùi Thanh Tùng", "0909777888", "Nhân viên")
            };

            var addedStaff = false;
            foreach (var item in staffTemplates)
            {
                if (existingEmployeeCount >= 10) break;
                if (!existingUsernames.Add(item.Username)) continue;

                var account = new Account
                {
                    Username = item.Username,
                    Password = BCrypt.Net.BCrypt.HashPassword(item.Password),
                    Role = item.Role,
                    Status = item.Status
                };
                context.Accounts.Add(account);
                await context.SaveChangesAsync();

                context.Employees.Add(new Employee
                {
                    AccountID = account.AccountID,
                    FullName = item.FullName,
                    Phone = item.Phone,
                    Position = item.Position
                });
                existingEmployeeCount++;
                addedStaff = true;
            }

            if (addedStaff)
                await context.SaveChangesAsync();
        }

        // 9.2 Bổ sung Khách hàng (Customer + Account Online) đạt tối thiểu 20 khách hàng
        var existingCustomerCount = await context.Customers.CountAsync();
        if (existingCustomerCount < 20)
        {
            var existingUsernames = new HashSet<string>(
                await context.Accounts.Select(a => a.Username).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);
            var existingPhones = new HashSet<string>(
                await context.Customers.Where(c => c.Phone != null && c.Phone != "").Select(c => c.Phone!).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            var customerTemplates = new (string? Username, string Status, string LastName, string FirstName, string Phone, string Address)[]
            {
                ("cust03", AccountStatus.Active, "Phạm Minh", "Tuấn", "0913000001", "24 Hai Bà Trưng, Quận 1, TP.HCM"),
                ("cust04", AccountStatus.Active, "Lê Hoàng", "Yến", "0913000002", "88 Cách Mạng Tháng 8, Quận 3, TP.HCM"),
                ("cust05", AccountStatus.Active, "Nguyễn Gia", "Bảo", "0913000003", "152 Nguyễn Thị Minh Khai, Quận 3, TP.HCM"),
                ("cust06", AccountStatus.Active, "Trần Ngọc", "Hân", "0913000004", "67 Phan Đăng Lưu, Phú Nhuận, TP.HCM"),
                ("cust07", AccountStatus.Active, "Vũ Đình", "Khoa", "0913000005", "310 Cộng Hòa, Tân Bình, TP.HCM"),
                ("cust08", AccountStatus.Active, "Đỗ Thị Kim", "Ngân", "0913000006", "45 Điện Biên Phủ, Bình Thạnh, TP.HCM"),
                ("cust09", AccountStatus.Active, "Huỳnh Tấn", "Phát", "0913000007", "118 Sư Vạn Hạnh, Quận 10, TP.HCM"),
                ("cust10", AccountStatus.Active, "Bùi Minh", "Thư", "0913000008", "205 Nguyễn Văn Cừ, Quận 5, TP.HCM"),
                ("cust11", AccountStatus.Inactive, "Ngô Quang", "Hải", "0913000009", "92 Lê Văn Sỹ, Quận 3, TP.HCM"),
                ("cust12", AccountStatus.Inactive, "Dương Thanh", "Trúc", "0913000010", "14 Trường Sơn, Tân Bình, TP.HCM"),
                (null, AccountStatus.Active, "Trương Quốc", "Vinh", "0938111001", "210 Xô Viết Nghệ Tĩnh, Bình Thạnh, TP.HCM"),
                (null, AccountStatus.Active, "Mai Phương", "Thảo", "0938111002", "75 Nguyễn Trãi, Quận 1, TP.HCM"),
                (null, AccountStatus.Active, "Lý Hoàng", "Nam", "0938111003", "33 Hoàng Văn Thụ, Phú Nhuận, TP.HCM"),
                (null, AccountStatus.Active, "Phan Thị Lan", "Anh", "0938111004", "190 Lý Thường Kiệt, Quận 10, TP.HCM"),
                (null, AccountStatus.Active, "Cao Văn", "Hùng", "0938111005", "540 Quang Trung, Gò Vấp, TP.HCM"),
                (null, AccountStatus.Active, "Tạ Ngọc", "Diễm", "0938111006", "12 Nguyễn Hữu Cảnh, Bình Thạnh, TP.HCM")
            };

            var addedCustomers = false;
            foreach (var item in customerTemplates)
            {
                if (existingCustomerCount >= 20) break;
                if (!existingPhones.Add(item.Phone)) continue;

                int? accountId = null;
                if (!string.IsNullOrWhiteSpace(item.Username) && existingUsernames.Add(item.Username))
                {
                    var account = new Account
                    {
                        Username = item.Username,
                        Password = BCrypt.Net.BCrypt.HashPassword("customer123"),
                        Role = AccountRole.Customer,
                        Status = item.Status
                    };
                    context.Accounts.Add(account);
                    await context.SaveChangesAsync();
                    accountId = account.AccountID;
                }

                context.Customers.Add(new Customer
                {
                    AccountID = accountId,
                    LastName = item.LastName,
                    FirstName = item.FirstName,
                    Phone = item.Phone,
                    Address = item.Address
                });
                existingCustomerCount++;
                addedCustomers = true;
            }

            if (addedCustomers)
                await context.SaveChangesAsync();
        }

        // 9.3 Bổ sung Loại sản phẩm (Category) đạt tối thiểu 10 loại
        var existingCategoryCount = await context.Categories.CountAsync();
        if (existingCategoryCount < 10)
        {
            var existingCategoryNames = new HashSet<string>(
                await context.Categories.Select(c => c.CategoryName).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            var categoryTemplates = new (string Name, bool IsActive)[]
            {
                ("Bánh quy & Cookies", true),
                ("Bánh bông lan & Chiffon", true),
                ("Bánh Tart & Pie", true),
                ("Bánh lạnh & Cheesecake", true),
                ("Bánh trung thu & Theo mùa", true),
                ("Đồ uống kèm bánh", true),
                ("Combo quà tặng sự kiện", false)
            };

            var addedCategories = false;
            foreach (var item in categoryTemplates)
            {
                if (existingCategoryCount >= 10) break;
                if (!existingCategoryNames.Add(item.Name)) continue;

                context.Categories.Add(new Category
                {
                    CategoryName = item.Name,
                    IsActive = item.IsActive
                });
                existingCategoryCount++;
                addedCategories = true;
            }

            if (addedCategories)
                await context.SaveChangesAsync();
        }

        // 9.4 Bổ sung Sản phẩm (Product) đạt tối thiểu 20 sản phẩm
        var allCategories = await context.Categories.OrderBy(c => c.CategoryID).ToListAsync();
        var existingProductCount = await context.Products.CountAsync();
        if (existingProductCount < 20 && allCategories.Count > 0)
        {
            int ResolveCategoryId(string preferredName, int fallbackIndex)
            {
                var found = allCategories.FirstOrDefault(c => c.CategoryName.Equals(preferredName, StringComparison.OrdinalIgnoreCase));
                return found?.CategoryID ?? allCategories[fallbackIndex % allCategories.Count].CategoryID;
            }

            var existingProductNames = new HashSet<string>(
                await context.Products.Select(p => p.ProductName).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            var productTemplates = new (string CategoryName, int FallbackIdx, string Name, string Desc, decimal Price, int Qty, string ImageUrl, bool IsActive)[]
            {
                ("Bánh kem sinh nhật", 0, "Bánh Kem Red Velvet Phô Mai 20cm", "Cốt bánh nhung đỏ mịn ẩm kết hợp lớp kem phô mai béo nhẹ thơm mùi vani tự nhiên.", 460000m, 14, "/assets/images/products/black-forest.jpg", true),
                ("Bánh kem sinh nhật", 0, "Bánh Kem Matcha Trà Xanh Nhật 22cm", "Hương trà xanh Uji đậm vị hòa quyện cùng kem tươi đánh bông ít ngọt.", 450000m, 4, "/assets/images/products/corn-cake.jpg", true),
                ("Bánh ngọt & Mousse", 1, "Bánh Mousse Chanh Dây Nhiệt Đới", "Lớp mousse chanh dây chua ngọt thanh mát phủ gương bóng tự nhiên.", 270000m, 22, "/assets/images/products/mousse.jpg", true),
                ("Bánh ngọt & Mousse", 1, "Bánh Mousse Xoài Cát Hòa Lộc", "Xoài chín tự nhiên kết hợp kem tươi whipping mịn mượt, thơm dịu.", 285000m, 3, "/assets/images/products/mousse.jpg", true),
                ("Bánh mì & Croissant", 2, "Bánh Mì Bơ Tỏi Phô Mai Hàn Quốc", "Vỏ bánh giòn thơm mùi bơ tỏi, nhân kem phô mai béo ngậy tan chảy.", 95000m, 35, "/assets/images/products/brioche.jpg", true),
                ("Bánh mì & Croissant", 2, "Pain au Chocolat Bơ Pháp (Hộp 4)", "Bánh ngàn lớp nhân sô cô la đen Bỉ nguyên chất nướng vàng giòn.", 165000m, 28, "/assets/images/products/croissant.jpg", true),
                ("Bánh quy & Cookies", 3, "Hộp Cookies Bơ Hạnh Nhân Hảo Hạng", "Bánh quy bơ giòn tan rắc lát hạnh nhân nướng thơm bùi, thích hợp làm quà tặng.", 145000m, 50, "/assets/images/products/croissant.jpg", true),
                ("Bánh quy & Cookies", 3, "Cookies Sô Cô La Chip Hạt Óc Chó", "Cookies mềm dẻo phong cách Mỹ với hạt óc chó giòn và sô cô la chip đậm vị.", 135000m, 2, "/assets/images/products/black-forest.jpg", true),
                ("Bánh bông lan & Chiffon", 4, "Bánh Bông Lan Trứng Muối Chà Bông", "Cốt bông lan mềm xốp phủ sốt dầu trứng béo mịn, trứng muối bùi và chà bông gà.", 210000m, 18, "/assets/images/products/corn-cake.jpg", true),
                ("Bánh Tart & Pie", 5, "Set Bánh Tart Trứng Bồ Đào Nha (Hộp 6)", "Đế bánh ngàn lớp giòn rụm cùng nhân kem trứng nướng cháy cạnh thơm lừng.", 150000m, 0, "/assets/images/products/brioche.jpg", true),
                ("Bánh lạnh & Cheesecake", 6, "Basque Burnt Cheesecake Phô Mai Cháy", "Bánh phô mai nướng kiểu Tây Ban Nha mềm mịn tan trong miệng, thơm caramel nhẹ.", 390000m, 12, "/assets/images/products/tiramisu.jpg", true),
                ("Bánh lạnh & Cheesecake", 6, "Cheesecake Việt Quất Tươi Lạnh", "Đế bánh quy bơ giòn hòa quyện lớp cream cheese mát lạnh và mứt việt quất.", 320000m, 0, "/assets/images/products/mousse.jpg", true),
                ("Đồ uống kèm bánh", 8, "Trà Đào Cam Sả Mật Ong (Chai 500ml)", "Trà đen ủ lạnh thanh mát kết hợp đào miếng giòn và hương sả dịu nhẹ.", 55000m, 40, "/assets/images/products/tiramisu.jpg", false),
                ("Combo quà tặng sự kiện", 9, "Combo Tiệc Trà Chiều Hoàng Gia", "Gồm 1 Tiramisu Ý, 1 hộp Croissant và 1 hộp Cookies bơ hạnh nhân cao cấp.", 550000m, 10, "/assets/images/products/black-forest.jpg", false)
            };

            var addedProducts = false;
            foreach (var item in productTemplates)
            {
                if (existingProductCount >= 20) break;
                if (!existingProductNames.Add(item.Name)) continue;

                context.Products.Add(new Product
                {
                    CategoryID = ResolveCategoryId(item.CategoryName, item.FallbackIdx),
                    ProductName = item.Name,
                    Description = item.Desc,
                    Price = item.Price,
                    Quantity = item.Qty,
                    ImageURL = item.ImageUrl,
                    IsActive = item.IsActive
                });
                existingProductCount++;
                addedProducts = true;
            }

            if (addedProducts)
                await context.SaveChangesAsync();
        }

        // 9.5 Bổ sung Khuyến mãi (Promotion) đạt tối thiểu 10 chương trình (đủ 3 loại & đa dạng trạng thái)
        var allProducts = await context.Products.OrderBy(p => p.ProductID).ToListAsync();
        var existingPromotionCount = await context.Promotions.CountAsync();
        if (existingPromotionCount < 10)
        {
            var existingPromoCodes = new HashSet<string>(
                await context.Promotions.Select(p => p.PromotionCode).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            // 1. OrderTier sắp hết hạn (trong 5 ngày)
            if (existingPromotionCount < 10 && existingPromoCodes.Add("TIER500K"))
            {
                var p = new Promotion
                {
                    PromotionCode = "TIER500K",
                    PromotionName = "Ưu đãi hóa đơn từ 500K cuối tuần",
                    PromotionType = PromotionType.OrderTier,
                    StartDate = today.AddDays(-10),
                    EndDate = today.AddDays(5),
                    Description = "Tự động giảm 12% (tối đa 100.000đ) cho hóa đơn từ 500.000đ",
                    Status = PromotionStatus.Inactive
                };
                context.Promotions.Add(p);
                await context.SaveChangesAsync();
                context.PromotionOrderTiers.Add(new PromotionOrderTier
                {
                    PromotionID = p.PromotionID,
                    MinOrderAmount = 500000m,
                    DiscountPercent = 12m,
                    MaxDiscountAmount = 100000m
                });
                await context.SaveChangesAsync();
                existingPromotionCount++;
            }

            // 2. OrderTier sắp diễn ra (Upcoming)
            if (existingPromotionCount < 10 && existingPromoCodes.Add("TIER800K"))
            {
                var p = new Promotion
                {
                    PromotionCode = "TIER800K",
                    PromotionName = "Siêu ưu đãi tiệc lớn trên 800K",
                    PromotionType = PromotionType.OrderTier,
                    StartDate = today.AddDays(7),
                    EndDate = today.AddDays(60),
                    Description = "Giảm trực tiếp 120.000đ cho hóa đơn đặt tiệc từ 800.000đ",
                    Status = PromotionStatus.Active
                };
                context.Promotions.Add(p);
                await context.SaveChangesAsync();
                context.PromotionOrderTiers.Add(new PromotionOrderTier
                {
                    PromotionID = p.PromotionID,
                    MinOrderAmount = 800000m,
                    DiscountPercent = 0m,
                    DiscountAmount = 120000m,
                    MaxDiscountAmount = 120000m
                });
                await context.SaveChangesAsync();
                existingPromotionCount++;
            }

            // 3. Product promo tạm dừng
            if (existingPromotionCount < 10 && existingPromoCodes.Add("SALE_MOUSSE") && allProducts.Count >= 4)
            {
                var p = new Promotion
                {
                    PromotionCode = "SALE_MOUSSE",
                    PromotionName = "Tuần lễ Bánh Mousse & Phô Mai",
                    PromotionType = PromotionType.Product,
                    StartDate = today.AddDays(-5),
                    EndDate = today.AddDays(25),
                    Description = "Giảm trực tiếp 10% cho các dòng bánh Mousse tươi",
                    Status = PromotionStatus.Inactive
                };
                context.Promotions.Add(p);
                await context.SaveChangesAsync();
                context.PromotionProducts.Add(new PromotionProduct
                {
                    PromotionID = p.PromotionID,
                    ProductID = allProducts[3].ProductID,
                    DiscountPercent = 10m,
                    MaxDiscountAmount = 40000m
                });
                await context.SaveChangesAsync();
                existingPromotionCount++;
            }

            // 4. Product promo đã hết hạn / tạm dừng
            if (existingPromotionCount < 10 && existingPromoCodes.Add("SALE_SEASON") && allProducts.Count >= 2)
            {
                var p = new Promotion
                {
                    PromotionCode = "SALE_SEASON",
                    PromotionName = "Khuyến mãi Bánh Mùa Lễ Hội",
                    PromotionType = PromotionType.Product,
                    StartDate = today.AddDays(-60),
                    EndDate = today.AddDays(-10),
                    Description = "Chương trình ưu đãi 20% theo mùa đã kết thúc",
                    Status = PromotionStatus.Inactive
                };
                context.Promotions.Add(p);
                await context.SaveChangesAsync();
                context.PromotionProducts.Add(new PromotionProduct
                {
                    PromotionID = p.PromotionID,
                    ProductID = allProducts[1].ProductID,
                    DiscountPercent = 20m,
                    MaxDiscountAmount = 50000m
                });
                await context.SaveChangesAsync();
                existingPromotionCount++;
            }
        }

        // Đảm bảo hệ thống chỉ có tối đa 2 chương trình khuyến mãi đang hoạt động cùng lúc
        var currentlyActivePromotions = await context.Promotions
            .Where(p => p.Status == PromotionStatus.Active && p.StartDate <= today && p.EndDate >= today)
            .OrderBy(p => p.PromotionCode == "BAKERY2026" ? 0 : p.PromotionCode == "SALE_TIRAMISU" ? 1 : 2)
            .ThenBy(p => p.PromotionID)
            .ToListAsync();

        if (currentlyActivePromotions.Count > 2)
        {
            foreach (var extraPromo in currentlyActivePromotions.Skip(2))
            {
                extraPromo.Status = PromotionStatus.Inactive;
            }
            await context.SaveChangesAsync();
        }

        // 9.6 Bổ sung Nhà cung cấp (Supplier) đạt tối thiểu 10 NCC + phân công SupplierProduct
        var existingSupplierCount = await context.Suppliers.CountAsync();
        if (existingSupplierCount < 10)
        {
            var existingSupplierNames = new HashSet<string>(
                await context.Suppliers.Select(s => s.SupplierName).ToListAsync(),
                StringComparer.OrdinalIgnoreCase);

            var supplierTemplates = new (string Name, string Phone, string Address, bool IsActive)[]
            {
                ("Công ty TNHH Bột Mì Đại Phong", "02837654321", "KCN Hiệp Phước, Nhà Bè, TP.HCM", true),
                ("Công ty TNHH Bơ Sữa Anchor Việt Nam", "02838998877", "72 Lê Thánh Tôn, Quận 1, TP.HCM", true),
                ("Công ty Cổ phần Đường Biên Hòa", "02513836199", "KCN Biên Hòa 1, Đồng Nai", true),
                ("Công ty TNHH Trái Cây Tươi Đà Lạt Farm", "02633822456", "28 Hùng Vương, TP. Đà Lạt, Lâm Đồng", true),
                ("Công ty TNHH Bao Bì Hộp Bánh Sài Gòn", "02838445566", "KCN Vĩnh Lộc, Bình Tân, TP.HCM", true),
                ("Công ty TNHH Cacao & Chocolate Marou", "02838221100", "169 Calmette, Quận 1, TP.HCM", false),
                ("Công ty TNHH Nguyên Liệu Làm Bánh Á Âu", "02839112233", "412 Nguyễn Thị Minh Khai, Quận 3, TP.HCM", false)
            };

            var addedSuppliers = false;
            foreach (var item in supplierTemplates)
            {
                if (existingSupplierCount >= 10) break;
                if (!existingSupplierNames.Add(item.Name)) continue;

                context.Suppliers.Add(new Supplier
                {
                    SupplierName = item.Name,
                    Phone = item.Phone,
                    Address = item.Address,
                    IsActive = item.IsActive
                });
                existingSupplierCount++;
                addedSuppliers = true;
            }

            if (addedSuppliers)
                await context.SaveChangesAsync();
        }

        // Đảm bảo mỗi sản phẩm đều có ít nhất 1 nhà cung cấp & giá nhập vốn (PurchasePrice)
        var allSuppliers = await context.Suppliers.OrderBy(s => s.SupplierID).ToListAsync();
        var activeSuppliers = allSuppliers.Where(s => s.IsActive).ToList();
        if (activeSuppliers.Count > 0 && allProducts.Count > 0)
        {
            var existingLinks = new HashSet<(int SupplierId, int ProductId)>(
                await context.SupplierProducts.Select(sp => new { sp.SupplierID, sp.ProductID })
                    .ToListAsync()
                    .ContinueWith(t => t.Result.Select(x => (x.SupplierID, x.ProductID))));

            var addedLinks = false;
            for (int i = 0; i < allProducts.Count; i++)
            {
                var prod = allProducts[i];
                var sup = activeSuppliers[i % activeSuppliers.Count];
                var costPrice = Math.Round(prod.Price * 0.58m / 1000m, MidpointRounding.AwayFromZero) * 1000m;
                if (costPrice < 10000m) costPrice = 15000m;

                if (existingLinks.Add((sup.SupplierID, prod.ProductID)))
                {
                    context.SupplierProducts.Add(new SupplierProduct
                    {
                        SupplierID = sup.SupplierID,
                        ProductID = prod.ProductID,
                        PurchasePrice = costPrice
                    });
                    addedLinks = true;
                }
            }

            if (addedLinks)
                await context.SaveChangesAsync();
        }

        // 9.7 Bổ sung Phiếu nhập kho (ImportReceipt) đạt tối thiểu 10 phiếu (rải đều các tháng + đủ 3 trạng thái)
        var allEmployees = await context.Employees.OrderBy(e => e.EmployeeID).ToListAsync();
        var existingReceiptCount = await context.ImportReceipts.CountAsync();
        if (existingReceiptCount < 10 && activeSuppliers.Count > 0 && allEmployees.Count > 0 && allProducts.Count >= 4)
        {
            var receiptSchedules = new (int DaysAgo, string Status, string Note)[]
            {
                (155, ImportReceiptStatus.Completed, "Nhập lô bánh và nguyên liệu định kỳ đầu quý"),
                (125, ImportReceiptStatus.Completed, "Nhập bổ sung bơ sữa và cốt bánh tháng trước"),
                (95, ImportReceiptStatus.Completed, "Nhập hàng đợt cao điểm giữa quý"),
                (68, ImportReceiptStatus.Completed, "Nhập bánh ngọt, mousse và nguyên liệu trang trí"),
                (42, ImportReceiptStatus.Completed, "Nhập bổ sung tồn kho cuối tháng"),
                (21, ImportReceiptStatus.Completed, "Nhập đợt hàng phục vụ đơn đặt tiệc"),
                (6, ImportReceiptStatus.Completed, "Nhập hàng tươi đầu tuần"),
                (2, ImportReceiptStatus.Pending, "Phiếu nhập hàng mới về, chờ Quản trị viên kiểm đếm và duyệt"),
                (0, ImportReceiptStatus.Pending, "Phiếu nhập bổ sung các món sắp hết hàng trong ca trực"),
                (15, ImportReceiptStatus.Cancelled, "Hủy phiếu do nhà cung cấp giao thiếu chứng từ kiểm định")
            };

            var needed = 10 - existingReceiptCount;
            var addedReceipts = new List<ImportReceipt>();
            for (int i = 0; i < needed && i < receiptSchedules.Length; i++)
            {
                var spec = receiptSchedules[i];
                var sup = activeSuppliers[i % activeSuppliers.Count];
                var emp = allEmployees[i % allEmployees.Count];
                var p1 = allProducts[(i * 2) % allProducts.Count];
                var p2 = allProducts[(i * 2 + 1) % allProducts.Count];

                var u1 = Math.Round(p1.Price * 0.58m / 1000m, MidpointRounding.AwayFromZero) * 1000m;
                var u2 = Math.Round(p2.Price * 0.58m / 1000m, MidpointRounding.AwayFromZero) * 1000m;
                var q1 = 10 + (i % 4) * 5;
                var q2 = 8 + (i % 3) * 4;
                var sub1 = u1 * q1;
                var sub2 = u2 * q2;

                var receipt = new ImportReceipt
                {
                    SupplierID = sup.SupplierID,
                    EmployeeID = emp.EmployeeID,
                    ReceiptDate = today.AddDays(-spec.DaysAgo).AddHours(9 + (i % 6)),
                    Note = spec.Note,
                    Status = spec.Status,
                    TotalAmount = sub1 + sub2
                };

                receipt.ImportReceiptDetails.Add(new ImportReceiptDetail
                {
                    ProductID = p1.ProductID,
                    Quantity = q1,
                    UnitPrice = u1,
                    SubTotal = sub1
                });

                if (p2.ProductID != p1.ProductID)
                {
                    receipt.ImportReceiptDetails.Add(new ImportReceiptDetail
                    {
                        ProductID = p2.ProductID,
                        Quantity = q2,
                        UnitPrice = u2,
                        SubTotal = sub2
                    });
                }
                else
                {
                    receipt.TotalAmount = sub1;
                }

                addedReceipts.Add(receipt);
            }

            if (addedReceipts.Count > 0)
            {
                context.ImportReceipts.AddRange(addedReceipts);
                await context.SaveChangesAsync();
            }
        }

        // Đảm bảo tháng hiện tại luôn có ít nhất 1 phiếu nhập kho đã hoàn tất để KPI "Chi nhập kho" không bị 0đ
        var currentMonthStart = new DateTime(today.Year, today.Month, 1);
        var hasCurrentMonthCompletedImport = await context.ImportReceipts
            .AnyAsync(r => r.Status == ImportReceiptStatus.Completed && r.ReceiptDate >= currentMonthStart && r.ReceiptDate <= now);

        if (!hasCurrentMonthCompletedImport && activeSuppliers.Count > 0 && allEmployees.Count > 0 && allProducts.Count >= 2)
        {
            var sup = activeSuppliers[0];
            var emp = allEmployees[0];
            var p1 = allProducts[0];
            var p2 = allProducts[1];
            var u1 = Math.Round(p1.Price * 0.58m / 1000m, MidpointRounding.AwayFromZero) * 1000m;
            var u2 = Math.Round(p2.Price * 0.58m / 1000m, MidpointRounding.AwayFromZero) * 1000m;
            var q1 = 12;
            var q2 = 10;
            var sub1 = u1 * q1;
            var sub2 = u2 * q2;
            var receiptDate = today.AddDays(-Math.Min(3, Math.Max(0, today.Day - 1))).AddHours(9);
            if (receiptDate > now) receiptDate = now.AddHours(-2);

            var monthReceipt = new ImportReceipt
            {
                SupplierID = sup.SupplierID,
                EmployeeID = emp.EmployeeID,
                ReceiptDate = receiptDate,
                Note = "Nhập bổ sung bánh tươi và nguyên liệu định kỳ trong tháng",
                Status = ImportReceiptStatus.Completed,
                TotalAmount = sub1 + sub2
            };
            monthReceipt.ImportReceiptDetails.Add(new ImportReceiptDetail
            {
                ProductID = p1.ProductID,
                Quantity = q1,
                UnitPrice = u1,
                SubTotal = sub1
            });
            monthReceipt.ImportReceiptDetails.Add(new ImportReceiptDetail
            {
                ProductID = p2.ProductID,
                Quantity = q2,
                UnitPrice = u2,
                SubTotal = sub2
            });
            context.ImportReceipts.Add(monthReceipt);
            await context.SaveChangesAsync();
        }

        // 9.8 Bổ sung Đơn hàng (Orders) đạt tối thiểu 20 đơn & rải đều 4 quý + 7 ngày gần nhất để biểu đồ thống kê không bị trống
        var allCustomers = await context.Customers.OrderBy(c => c.CustomerID).ToListAsync();
        var activeProducts = allProducts.Where(p => p.IsActive).ToList();
        if (activeProducts.Count == 0) activeProducts = allProducts;

        if (allCustomers.Count > 0 && activeProducts.Count >= 4)
        {
            var onlineCustomers = allCustomers.Where(c => c.AccountID != null).ToList();
            if (onlineCustomers.Count == 0) onlineCustomers = allCustomers;
            var posCustomers = allCustomers.Where(c => c.AccountID == null).ToList();
            if (posCustomers.Count == 0) posCustomers = allCustomers;

            Order BuildSampleOrder(
                int seedIndex,
                DateTime orderDate,
                bool isPos,
                string status,
                string paymentMethod,
                string? note = null,
                decimal discountRate = 0m)
            {
                var cust = isPos
                    ? posCustomers[seedIndex % posCustomers.Count]
                    : onlineCustomers[seedIndex % onlineCustomers.Count];
                var emp = (status == OrderStatus.Pending && !isPos)
                    ? null
                    : (allEmployees.Count > 0 ? allEmployees[seedIndex % allEmployees.Count] : null);

                var p1 = activeProducts[(seedIndex * 3) % activeProducts.Count];
                var p2 = activeProducts[(seedIndex * 3 + 2) % activeProducts.Count];
                var q1 = 1 + (seedIndex % 2);
                var q2 = 1 + ((seedIndex + 1) % 2);

                var sub1 = p1.Price * q1;
                var sub2 = p2.ProductID != p1.ProductID ? p2.Price * q2 : 0m;
                var total = sub1 + sub2;
                var discount = discountRate > 0m
                    ? Math.Round(total * discountRate / 1000m, MidpointRounding.AwayFromZero) * 1000m
                    : 0m;
                var finalAmount = Math.Max(0m, total - discount);

                var paymentStatus = status == OrderStatus.Completed
                    || isPos
                    || paymentMethod is PaymentMethod.BankTransfer or PaymentMethod.VNPAY or PaymentMethod.MoMo
                    ? PaymentStatus.Paid
                    : PaymentStatus.Unpaid;

                var order = new Order
                {
                    CustomerID = cust.CustomerID,
                    EmployeeID = emp?.EmployeeID,
                    OrderDate = orderDate,
                    TotalAmount = total,
                    DiscountAmount = discount,
                    FinalAmount = finalAmount,
                    ReceiverName = cust.FullName,
                    ReceiverPhone = cust.Phone,
                    ShippingAddress = isPos
                        ? "Nhận tại quầy BakerySystem"
                        : (!string.IsNullOrWhiteSpace(cust.Address) ? cust.Address : "123 Lê Lợi, Quận 1, TP.HCM"),
                    Note = note ?? (isPos ? $"Bán tại quầy cho khách {cust.FullName}" : "Giao bánh đúng giờ, bảo quản lạnh"),
                    PaymentMethod = paymentMethod,
                    PaymentStatus = paymentStatus,
                    Status = status
                };

                order.OrderDetails.Add(new OrderDetail
                {
                    ProductID = p1.ProductID,
                    Quantity = q1,
                    UnitPrice = p1.Price,
                    DiscountAmount = 0m,
                    SubTotal = sub1
                });

                if (p2.ProductID != p1.ProductID)
                {
                    order.OrderDetails.Add(new OrderDetail
                    {
                        ProductID = p2.ProductID,
                        Quantity = q2,
                        UnitPrice = p2.Price,
                        DiscountAmount = 0m,
                        SubTotal = sub2
                    });
                }

                return order;
            }

            var ordersToAdd = new List<Order>();
            var existingOrderCount = await context.Orders.CountAsync();

            // A. Nếu tổng số đơn < 20 (ví dụ DB mới), bù thêm cho đủ ít nhất 20 đơn rải đều từ đầu năm tới hôm nay
            if (existingOrderCount < 20)
            {
                var baseSchedules = new (DateTime Date, bool IsPos, string Status, string Payment, decimal DiscountRate, string? Note)[]
                {
                    (new DateTime(today.Year, 1, 18, 10, 15, 0), true, OrderStatus.Completed, "Cash", 0m, "Mua bánh sáng tại quầy"),
                    (new DateTime(today.Year, 2, 14, 15, 30, 0), false, OrderStatus.Completed, PaymentMethod.VNPAY, 0.10m, "Đơn quà tặng Valentine"),
                    (new DateTime(today.Year, 3, 8, 11, 20, 0), false, OrderStatus.Completed, PaymentMethod.BankTransfer, 0.10m, "Đặt bánh chúc mừng 8/3"),
                    (new DateTime(today.Year, 4, 20, 16, 45, 0), true, OrderStatus.Completed, "Cash", 0m, null),
                    (new DateTime(today.Year, 5, 19, 14, 10, 0), false, OrderStatus.Completed, PaymentMethod.MoMo, 0.08m, "Giao giờ hành chính"),
                    (new DateTime(today.Year, 6, 12, 9, 50, 0), true, OrderStatus.Completed, PaymentMethod.BankTransfer, 0m, null),
                    (new DateTime(today.Year, 7, 22, 17, 20, 0), false, OrderStatus.Completed, PaymentMethod.COD, 0m, "Gọi trước khi giao 15 phút"),
                    (new DateTime(today.Year, 8, 15, 13, 40, 0), true, OrderStatus.Completed, "Cash", 0.05m, null),
                    (new DateTime(today.Year, 9, 25, 18, 5, 0), false, OrderStatus.Completed, PaymentMethod.VNPAY, 0.10m, "Bánh sinh nhật kèm nến"),
                    (today.AddDays(-25).AddHours(11), false, OrderStatus.Completed, PaymentMethod.BankTransfer, 0m, null),
                    (today.AddDays(-14).AddHours(15), true, OrderStatus.Completed, "Cash", 0m, null),
                    (today.AddDays(-6).AddHours(10), true, OrderStatus.Completed, "Cash", 0m, null),
                    (today.AddDays(-5).AddHours(14), false, OrderStatus.Completed, PaymentMethod.MoMo, 0.10m, null),
                    (today.AddDays(-4).AddHours(16), false, OrderStatus.Completed, PaymentMethod.COD, 0m, null),
                    (today.AddDays(-3).AddHours(11), true, OrderStatus.Completed, PaymentMethod.BankTransfer, 0m, null),
                    (today.AddDays(-2).AddHours(17), false, OrderStatus.Completed, PaymentMethod.VNPAY, 0.08m, null),
                    (today.AddDays(-1).AddHours(15), false, OrderStatus.Cancelled, PaymentMethod.COD, 0m, "Lý do từ chối/hủy: Khách thay đổi lịch nhận bánh"),
                    (now.AddHours(-2), true, OrderStatus.Completed, "Cash", 0m, "Khách mua trực tiếp ca sáng"),
                    (now.AddMinutes(-55), false, OrderStatus.Confirmed, PaymentMethod.BankTransfer, 0m, "Đang đóng gói chuẩn bị giao"),
                    (now.AddMinutes(-20), false, OrderStatus.Pending, PaymentMethod.COD, 0m, "Giao trong buổi chiều giúp mình")
                };

                var neededOrders = 20 - existingOrderCount;
                for (int i = 0; i < baseSchedules.Length && ordersToAdd.Count < neededOrders; i++)
                {
                    var s = baseSchedules[i];
                    var orderDate = s.Date > now ? now.AddHours(-(i + 1)) : s.Date;
                    ordersToAdd.Add(BuildSampleOrder(i + 1, orderDate, s.IsPos, s.Status, s.Payment, s.Note, s.DiscountRate));
                }
            }

            // B. Đảm bảo mỗi quý đã qua trong năm hiện tại (Q1..Q4) đều có ít nhất 2 đơn Completed để biểu đồ Quý/Tháng không bị trống
            var currentQuarter = (today.Month - 1) / 3 + 1;
            var yearStart = new DateTime(today.Year, 1, 1);
            var existingYearCompletedDates = await context.Orders
                .AsNoTracking()
                .Where(o => o.Status == OrderStatus.Completed && o.OrderDate >= yearStart && o.OrderDate <= now)
                .Select(o => o.OrderDate)
                .ToListAsync();

            var combinedCompletedDates = existingYearCompletedDates
                .Concat(ordersToAdd.Where(o => o.Status == OrderStatus.Completed).Select(o => o.OrderDate))
                .ToList();

            for (int q = 1; q <= currentQuarter; q++)
            {
                var qStartMonth = (q - 1) * 3 + 1;
                var qEndMonth = q * 3;
                var countInQuarter = combinedCompletedDates.Count(d => d.Year == today.Year && d.Month >= qStartMonth && d.Month <= qEndMonth);

                for (int addIdx = countInQuarter; addIdx < 2; addIdx++)
                {
                    var targetMonth = Math.Min(today.Month, qStartMonth + addIdx);
                    var maxDay = targetMonth == today.Month ? Math.Max(1, today.Day - 1) : 20;
                    var targetDay = Math.Min(maxDay, 8 + addIdx * 10);
                    var targetDate = new DateTime(today.Year, targetMonth, targetDay, 10 + addIdx * 4, 30, 0);
                    if (targetDate > now) targetDate = now.AddHours(-2);

                    var isPos = addIdx % 2 == 0;
                    var pay = isPos ? "Cash" : (q % 2 == 0 ? PaymentMethod.VNPAY : PaymentMethod.BankTransfer);
                    var ord = BuildSampleOrder(q * 10 + addIdx, targetDate, isPos, OrderStatus.Completed, pay, null, addIdx == 1 ? 0.08m : 0m);
                    ordersToAdd.Add(ord);
                    combinedCompletedDates.Add(targetDate);
                }
            }

            // C. Đảm bảo trong 7 ngày gần nhất có ít nhất 3 đơn Completed để biểu đồ 7 ngày trên Dashboard luôn có dữ liệu
            var sevenDaysAgo = today.AddDays(-6);
            var recentCompletedCount = combinedCompletedDates.Count(d => d.Date >= sevenDaysAgo && d.Date <= today);
            for (int r = recentCompletedCount; r < 3; r++)
            {
                var targetDate = today.AddDays(-(r * 2 + 1)).AddHours(11 + r * 2);
                if (targetDate > now) targetDate = now.AddHours(-1);
                var isPos = r % 2 == 0;
                var pay = isPos ? "Cash" : PaymentMethod.MoMo;
                ordersToAdd.Add(BuildSampleOrder(50 + r, targetDate, isPos, OrderStatus.Completed, pay, null, r == 1 ? 0.10m : 0m));
            }

            // D. Đảm bảo mỗi sản phẩm đang bán đều có ít nhất 1 đơn Completed ở từng quý đã qua (Q1..currentQuarter) để bảng ma trận Quý không có ô 0đ
            var existingProductQuarters = await context.OrderDetails
                .AsNoTracking()
                .Where(d => d.Order.Status == OrderStatus.Completed && d.Order.OrderDate >= yearStart && d.Order.OrderDate <= now)
                .Select(d => new { d.ProductID, Quarter = (d.Order.OrderDate.Month - 1) / 3 + 1 })
                .Distinct()
                .ToListAsync();

            var coveredProductQuarters = existingProductQuarters
                .Select(x => (x.ProductID, x.Quarter))
                .ToHashSet();

            foreach (var pendingOrder in ordersToAdd.Where(o => o.Status == OrderStatus.Completed && o.OrderDate.Year == today.Year))
            {
                var qNum = (pendingOrder.OrderDate.Month - 1) / 3 + 1;
                foreach (var detail in pendingOrder.OrderDetails)
                {
                    coveredProductQuarters.Add((detail.ProductID, qNum));
                }
            }

            for (int q = 1; q <= currentQuarter; q++)
            {
                var missingProducts = activeProducts
                    .Where(p => !coveredProductQuarters.Contains((p.ProductID, q)))
                    .ToList();

                if (missingProducts.Count == 0)
                    continue;

                var qStartMonth = (q - 1) * 3 + 1;
                var qEndMonth = Math.Min(today.Month, q * 3);
                var chunkIndex = 0;

                foreach (var batch in missingProducts.Chunk(3))
                {
                    var targetMonth = qStartMonth + (chunkIndex % Math.Max(1, qEndMonth - qStartMonth + 1));
                    var maxDay = targetMonth == today.Month ? Math.Max(1, today.Day - 1) : 24;
                    var targetDay = Math.Min(maxDay, 6 + (chunkIndex * 5) % Math.Max(1, maxDay - 5));
                    var targetDate = new DateTime(today.Year, targetMonth, targetDay, 10 + (chunkIndex * 2) % 8, 20, 0);
                    if (targetDate > now) targetDate = now.AddHours(-2);

                    var isPos = (q + chunkIndex) % 2 == 0;
                    var cust = isPos
                        ? posCustomers[(q * 7 + chunkIndex) % posCustomers.Count]
                        : onlineCustomers[(q * 7 + chunkIndex) % onlineCustomers.Count];
                    var emp = allEmployees.Count > 0 ? allEmployees[(q + chunkIndex) % allEmployees.Count] : null;
                    var pay = isPos ? "Cash" : (chunkIndex % 2 == 0 ? PaymentMethod.BankTransfer : PaymentMethod.VNPAY);

                    var order = new Order
                    {
                        CustomerID = cust.CustomerID,
                        EmployeeID = emp?.EmployeeID,
                        OrderDate = targetDate,
                        ReceiverName = cust.FullName,
                        ReceiverPhone = cust.Phone,
                        ShippingAddress = isPos
                            ? "Nhận tại quầy BakerySystem"
                            : (!string.IsNullOrWhiteSpace(cust.Address) ? cust.Address : "123 Lê Lợi, Quận 1, TP.HCM"),
                        Note = isPos ? $"Bán tại quầy Quý {q}" : $"Đơn đặt bánh online Quý {q}",
                        PaymentMethod = pay,
                        PaymentStatus = PaymentStatus.Paid,
                        Status = OrderStatus.Completed
                    };

                    decimal total = 0m;
                    for (int idx = 0; idx < batch.Length; idx++)
                    {
                        var prod = batch[idx];
                        var qty = 1 + ((q + chunkIndex + idx) % 3);
                        var sub = prod.Price * qty;
                        total += sub;
                        order.OrderDetails.Add(new OrderDetail
                        {
                            ProductID = prod.ProductID,
                            Quantity = qty,
                            UnitPrice = prod.Price,
                            DiscountAmount = 0m,
                            SubTotal = sub
                        });
                        coveredProductQuarters.Add((prod.ProductID, q));
                    }

                    var discount = chunkIndex % 2 == 1
                        ? Math.Round(total * 0.05m / 1000m, MidpointRounding.AwayFromZero) * 1000m
                        : 0m;
                    order.TotalAmount = total;
                    order.DiscountAmount = discount;
                    order.FinalAmount = Math.Max(0m, total - discount);
                    ordersToAdd.Add(order);
                    chunkIndex++;
                }
            }

            if (ordersToAdd.Count > 0)
            {
                context.Orders.AddRange(ordersToAdd);
                await context.SaveChangesAsync();
            }
        }

        // 10. Seed mẫu Chương trình khuyến mãi nhiều Voucher (1-N) để minh họa trực quan
        if (!await context.Promotions.AnyAsync(p => p.PromotionCode == "NOEL2026"))
        {
            var multiPromo = new Promotion
            {
                PromotionCode = "NOEL2026",
                PromotionName = "Siêu Sale Lễ Hội & Năm Mới 2026",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-5),
                EndDate = DateTime.Today.AddDays(45),
                Description = "Chương trình ưu đãi lễ hội gồm nhiều mức voucher cho đơn vừa, đơn lớn và khách hàng VIP",
                Status = PromotionStatus.Active
            };
            context.Promotions.Add(multiPromo);
            await context.SaveChangesAsync();

            var sampleVouchers = new List<PromotionVoucher>
            {
                new()
                {
                    PromotionID = multiPromo.PromotionID,
                    VoucherCode = "NOEL10",
                    VoucherName = "Giảm 10% đơn từ 150K",
                    VoucherType = PromotionType.Invoice,
                    MinOrderAmount = 150000m,
                    DiscountPercent = 10m,
                    MaxDiscountAmount = 35000m,
                    UsageLimit = 100,
                    UsedCount = 0,
                    Status = PromotionStatus.Active
                },
                new()
                {
                    PromotionID = multiPromo.PromotionID,
                    VoucherCode = "NOEL50K",
                    VoucherName = "Giảm thẳng 50K đơn từ 400K",
                    VoucherType = PromotionType.Invoice,
                    MinOrderAmount = 400000m,
                    DiscountPercent = 0m,
                    DiscountAmount = 50000m,
                    UsageLimit = 50,
                    UsedCount = 0,
                    Status = PromotionStatus.Active
                },
                new()
                {
                    PromotionID = multiPromo.PromotionID,
                    VoucherCode = "NOELVIP",
                    VoucherName = "Ưu đãi VIP giảm 20% (chi tiêu từ 2 triệu)",
                    VoucherType = PromotionType.Customer,
                    MinOrderAmount = 250000m,
                    DiscountPercent = 20m,
                    MaxDiscountAmount = 150000m,
                    MinCustomerTotalSpent = 2000000m,
                    UsageLimit = 30,
                    UsedCount = 0,
                    Status = PromotionStatus.Active
                }
            };

            foreach (var v in sampleVouchers)
            {
                if (!await context.PromotionVouchers.AnyAsync(x => x.VoucherCode == v.VoucherCode))
                {
                    context.PromotionVouchers.Add(v);
                }
            }
            await context.SaveChangesAsync();
        }

        // 10.2 Seed thêm 1 chiến dịch mẫu nhiều Voucher thứ 2 (BIRTHDAY2026: Voucher hóa đơn + Voucher tự do)
        if (!await context.Promotions.AnyAsync(p => p.PromotionCode == "BIRTHDAY2026"))
        {
            var bdayPromo = new Promotion
            {
                PromotionCode = "BIRTHDAY2026",
                PromotionName = "Tuần Lễ Sinh Nhật Tiệm Bánh",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-2),
                EndDate = DateTime.Today.AddDays(30),
                Description = "Chiến dịch sinh nhật với 2 loại voucher: giảm % theo hóa đơn và voucher tự do giảm tiền mặt",
                Status = PromotionStatus.Inactive
            };
            context.Promotions.Add(bdayPromo);
            await context.SaveChangesAsync();

            var bdayVouchers = new List<PromotionVoucher>
            {
                new()
                {
                    PromotionID = bdayPromo.PromotionID,
                    VoucherCode = "BDAY15",
                    VoucherName = "Giảm 15% đơn từ 200K",
                    VoucherType = PromotionType.Invoice,
                    MinOrderAmount = 200000m,
                    DiscountPercent = 15m,
                    MaxDiscountAmount = 60000m,
                    UsageLimit = 120,
                    UsedCount = 0,
                    Status = PromotionStatus.Active
                },
                new()
                {
                    PromotionID = bdayPromo.PromotionID,
                    VoucherCode = "BDAY25K",
                    VoucherName = "Voucher tự do giảm thẳng 25K",
                    VoucherType = PromotionType.Customer,
                    MinOrderAmount = 120000m,
                    DiscountPercent = 0m,
                    DiscountAmount = 25000m,
                    MinCustomerTotalSpent = null,
                    UsageLimit = 200,
                    UsedCount = 0,
                    Status = PromotionStatus.Active
                }
            };

            foreach (var v in bdayVouchers)
            {
                if (!await context.PromotionVouchers.AnyAsync(x => x.VoucherCode == v.VoucherCode))
                {
                    context.PromotionVouchers.Add(v);
                }
            }
            await context.SaveChangesAsync();
        }

        // 10.3 Đảm bảo số chương trình đang hoạt động cùng lúc không vượt quá giới hạn hệ thống (tối đa 2)
        var todayDate = DateTime.Today;
        var currentlyActivePromos = await context.Promotions
            .Where(p => p.Status == PromotionStatus.Active && p.StartDate <= todayDate && p.EndDate >= todayDate)
            .OrderByDescending(p => p.PromotionCode == "NOEL2026")
            .ThenByDescending(p => p.StartDate)
            .ToListAsync();
        if (currentlyActivePromos.Count > 2)
        {
            foreach (var extra in currentlyActivePromos.Skip(2))
            {
                extra.Status = PromotionStatus.Inactive;
            }
            await context.SaveChangesAsync();
        }

        // 10.4 Cân bằng dữ liệu đơn hàng Hoàn tất cho Quý 1, Quý 2, Quý 3 năm hiện tại
        // để biểu đồ Top Sản Phẩm Theo Quý (Q1-Q4) hiển thị đều đẹp, có xu hướng tăng trưởng tự nhiên
        var balanceYear = DateTime.Today.Year;
        var balanceYearStart = new DateTime(balanceYear, 1, 1);
        var balanceNow = DateTime.Now;
        var hasSeasonalBalance = await context.Orders
            .AsNoTracking()
            .AnyAsync(o => o.OrderDate >= balanceYearStart && o.Note != null && o.Note.Contains("Đơn bánh theo mùa Quý"));

        if (!hasSeasonalBalance && DateTime.Today.Month >= 10)
        {
            var topProductIds = await context.OrderDetails
                .AsNoTracking()
                .Where(d => d.Order.Status == OrderStatus.Completed && d.Order.OrderDate >= balanceYearStart && d.Order.OrderDate <= balanceNow)
                .GroupBy(d => d.ProductID)
                .Select(g => new
                {
                    ProductID = g.Key,
                    TotalRevenue = g.Sum(x => x.SubTotal),
                    Q4Revenue = g.Where(x => x.Order.OrderDate.Month >= 10).Sum(x => x.SubTotal)
                })
                .OrderByDescending(x => x.TotalRevenue)
                .Take(6)
                .ToListAsync();

            var balanceProducts = await context.Products
                .AsNoTracking()
                .Where(p => p.IsActive && topProductIds.Select(x => x.ProductID).Contains(p.ProductID))
                .ToDictionaryAsync(p => p.ProductID);

            var balanceCustomers = await context.Customers.AsNoTracking().Take(8).ToListAsync();
            var balanceEmployees = await context.Employees.AsNoTracking().Take(4).ToListAsync();

            if (balanceProducts.Count > 0 && balanceCustomers.Count > 0)
            {
                // Tính doanh thu hiện có của từng sản phẩm Top trong Q1..Q3
                var existingQRev = await context.OrderDetails
                    .AsNoTracking()
                    .Where(d => d.Order.Status == OrderStatus.Completed
                             && d.Order.OrderDate >= balanceYearStart
                             && d.Order.OrderDate < new DateTime(balanceYear, 10, 1)
                             && balanceProducts.Keys.Contains(d.ProductID))
                    .GroupBy(d => new { d.ProductID, Quarter = (d.Order.OrderDate.Month - 1) / 3 + 1 })
                    .Select(g => new { g.Key.ProductID, g.Key.Quarter, Rev = g.Sum(x => x.SubTotal) })
                    .ToListAsync();

                var qRevLookup = existingQRev.ToDictionary(x => (x.ProductID, x.Quarter), x => x.Rev);
                var seasonalOrders = new List<Order>();

                // Hệ số tăng trưởng tự nhiên theo từng quý (Q1 -> Q2 -> Q3) so với Q4
                decimal[] quarterRatios = [0m, 0.58m, 0.72m, 0.84m];

                for (int rank = 0; rank < topProductIds.Count; rank++)
                {
                    var stat = topProductIds[rank];
                    if (!balanceProducts.TryGetValue(stat.ProductID, out var prod) || prod.Price <= 0)
                        continue;

                    var baselineQ4 = Math.Max(stat.Q4Revenue, 4_000_000m - rank * 400_000m);

                    for (int q = 1; q <= 3; q++)
                    {
                        var currentRev = qRevLookup.GetValueOrDefault((prod.ProductID, q), 0m);
                        // Thêm độ lệch nhẹ theo từng sản phẩm để 5 cột trong mỗi quý có chiều cao khác nhau tự nhiên
                        var productVariance = 0.88m + ((rank * 7 + q * 3) % 5) * 0.06m;
                        var targetRev = baselineQ4 * quarterRatios[q] * productVariance;
                        var missingRev = targetRev - currentRev;
                        if (missingRev < prod.Price)
                            continue;

                        var totalUnitsNeeded = Math.Clamp((int)Math.Round(missingRev / prod.Price), 2, 32);
                        // Chia thành 2 đơn khác tháng trong cùng quý
                        var firstOrderUnits = Math.Max(1, totalUnitsNeeded / 2);
                        var secondOrderUnits = Math.Max(1, totalUnitsNeeded - firstOrderUnits);
                        int[] splitUnits = [firstOrderUnits, secondOrderUnits];

                        for (int s = 0; s < splitUnits.Length; s++)
                        {
                            var qty = splitUnits[s];
                            var month = (q - 1) * 3 + 1 + ((rank + s) % 3);
                            var day = Math.Min(25, 6 + ((rank * 4 + s * 9 + q * 2) % 19));
                            var orderDate = new DateTime(balanceYear, month, day, 9 + ((rank + s * 3) % 9), 15 + (q * 10) % 40, 0);

                            var isPos = (q + rank + s) % 2 == 0;
                            var cust = balanceCustomers[(rank * 3 + q + s) % balanceCustomers.Count];
                            var emp = balanceEmployees.Count > 0 ? balanceEmployees[(q + s) % balanceEmployees.Count] : null;
                            var pay = isPos ? "Cash" : (s == 0 ? PaymentMethod.BankTransfer : PaymentMethod.VNPAY);
                            var lineTotal = prod.Price * qty;

                            var ord = new Order
                            {
                                CustomerID = cust.CustomerID,
                                EmployeeID = emp?.EmployeeID,
                                OrderDate = orderDate,
                                TotalAmount = lineTotal,
                                DiscountAmount = 0m,
                                FinalAmount = lineTotal,
                                ReceiverName = cust.FullName,
                                ReceiverPhone = cust.Phone,
                                ShippingAddress = isPos
                                    ? "Nhận tại quầy BakerySystem"
                                    : (!string.IsNullOrWhiteSpace(cust.Address) ? cust.Address : "123 Lê Lợi, Quận 1, TP.HCM"),
                                Note = $"Đơn bánh theo mùa Quý {q} ({prod.ProductName})",
                                PaymentMethod = pay,
                                PaymentStatus = PaymentStatus.Paid,
                                Status = OrderStatus.Completed
                            };
                            ord.OrderDetails.Add(new OrderDetail
                            {
                                ProductID = prod.ProductID,
                                Quantity = qty,
                                UnitPrice = prod.Price,
                                DiscountAmount = 0m,
                                SubTotal = lineTotal
                            });
                            seasonalOrders.Add(ord);
                        }
                    }
                }

                if (seasonalOrders.Count > 0)
                {
                    context.Orders.AddRange(seasonalOrders);
                    await context.SaveChangesAsync();
                }
            }
        }
    }
}
