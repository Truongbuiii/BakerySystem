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
                Status = PromotionStatus.Active
            };

            var promo3 = new Promotion
            {
                PromotionCode = "TIEMBANH20",
                PromotionName = "Tiệc Sinh Nhật & Sự Kiện",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-10),
                EndDate = DateTime.Today.AddDays(120),
                Description = "Mã voucher giảm 20% cho đơn bánh từ 500.000đ",
                Status = PromotionStatus.Active
            };

            var promo4 = new Promotion
            {
                PromotionCode = "BANHTUOI8",
                PromotionName = "Bánh Tươi Mỗi Ngày",
                PromotionType = PromotionType.Invoice,
                StartDate = DateTime.Today.AddDays(-15),
                EndDate = DateTime.Today.AddDays(180),
                Description = "Mã voucher giảm 8% cho mọi đơn hàng từ 100.000đ",
                Status = PromotionStatus.Active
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
                Status = PromotionStatus.Active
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
                        Status = PromotionStatus.Active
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
                        Status = PromotionStatus.Active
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
                            Status = PromotionStatus.Active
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
    }
}
