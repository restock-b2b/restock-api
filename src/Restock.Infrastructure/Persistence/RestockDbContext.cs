using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;
using Restock.Domain.Entities;

namespace Restock.Infrastructure.Persistence;

public partial class RestockDbContext : DbContext
{
    public RestockDbContext(DbContextOptions<RestockDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<AccountToken> AccountTokens { get; set; }

    public virtual DbSet<Address> Addresses { get; set; }

    public virtual DbSet<AuditLog> AuditLogs { get; set; }

    public virtual DbSet<Brand> Brands { get; set; }

    public virtual DbSet<Cart> Carts { get; set; }

    public virtual DbSet<CartItem> CartItems { get; set; }

    public virtual DbSet<Category> Categories { get; set; }

    public virtual DbSet<Company> Companies { get; set; }

    public virtual DbSet<IntegrationConnection> IntegrationConnections { get; set; }

    public virtual DbSet<IntegrationSyncRun> IntegrationSyncRuns { get; set; }

    public virtual DbSet<Inventory> Inventories { get; set; }

    public virtual DbSet<Notification> Notifications { get; set; }

    public virtual DbSet<Order> Orders { get; set; }

    public virtual DbSet<OrderItem> OrderItems { get; set; }

    public virtual DbSet<OrderStatusHistory> OrderStatusHistories { get; set; }

    public virtual DbSet<Partnership> Partnerships { get; set; }

    public virtual DbSet<Payment> Payments { get; set; }

    public virtual DbSet<Permission> Permissions { get; set; }

    public virtual DbSet<PriceList> PriceLists { get; set; }

    public virtual DbSet<PriceListItem> PriceListItems { get; set; }

    public virtual DbSet<Product> Products { get; set; }

    public virtual DbSet<ProductImage> ProductImages { get; set; }

    public virtual DbSet<RefreshToken> RefreshTokens { get; set; }

    public virtual DbSet<Role> Roles { get; set; }

    public virtual DbSet<User> Users { get; set; }

    public virtual DbSet<UserRole> UserRoles { get; set; }

    public virtual DbSet<Warehouse> Warehouses { get; set; }

    public virtual DbSet<Waybill> Waybills { get; set; }

    public virtual DbSet<WaybillItem> WaybillItems { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder
            .HasPostgresEnum("account_token_purpose", new[] { "email_verification", "password_reset", "invitation" })
            .HasPostgresEnum("cart_status", new[] { "active", "converted", "abandoned" })
            .HasPostgresEnum("company_status", new[] { "pending", "active", "suspended", "rejected" })
            .HasPostgresEnum("company_type", new[] { "distributor", "retailer", "both" })
            .HasPostgresEnum("integration_provider", new[] { "rs_ge", "fina", "optimo", "other" })
            .HasPostgresEnum("order_status", new[] { "draft", "placed", "confirmed", "preparing", "shipped", "delivered", "cancelled", "rejected" })
            .HasPostgresEnum("partnership_status", new[] { "pending", "approved", "rejected", "suspended" })
            .HasPostgresEnum("payment_method", new[] { "bank_transfer", "cash", "card", "credit" })
            .HasPostgresEnum("payment_status", new[] { "unpaid", "partially_paid", "paid", "overdue", "refunded" })
            .HasPostgresEnum("ui_language", new[] { "ka", "en" })
            .HasPostgresEnum("revoke_reason", new[] { "rotated", "logout", "logout_all", "reuse_detected", "password_changed", "admin_revoked" })
            .HasPostgresEnum("sync_entity", new[] { "products", "stock", "prices", "partners", "invoices" })
            .HasPostgresEnum("sync_status", new[] { "running", "success", "failed", "partial" })
            .HasPostgresEnum("unit_of_measure", new[] { "pcs", "kg", "g", "l", "ml", "m", "pack", "case" })
            .HasPostgresEnum("waybill_status", new[] { "draft", "created", "activated", "closed", "cancelled", "failed" })
            .HasPostgresExtension("citext")
            .HasPostgresExtension("pgcrypto");

        modelBuilder.Entity<AccountToken>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("account_tokens_pkey");

            entity.ToTable("account_tokens");

            entity.HasIndex(e => e.TokenHash, "account_tokens_token_hash_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.ConsumedAt).HasColumnName("consumed_at");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.Property(e => e.TokenHash).HasColumnName("token_hash");
            entity.Property(e => e.UserId).HasColumnName("user_id");

            entity.HasOne(d => d.User).WithMany(p => p.AccountTokens)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("account_tokens_user_id_fkey");
        });

        modelBuilder.Entity<Address>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("addresses_pkey");

            entity.ToTable("addresses");

            entity.HasIndex(e => e.CompanyId, "ux_addresses_one_default")
                .IsUnique()
                .HasFilter("(is_default AND is_active)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.City)
                .HasMaxLength(100)
                .HasColumnName("city");
            entity.Property(e => e.CompanyId).HasColumnName("company_id");
            entity.Property(e => e.ContactName)
                .HasMaxLength(150)
                .HasColumnName("contact_name");
            entity.Property(e => e.ContactPhone)
                .HasMaxLength(32)
                .HasColumnName("contact_phone");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.IsActive)
                .HasColumnName("is_active");
            entity.Property(e => e.IsDefault)
                .HasDefaultValue(false)
                .HasColumnName("is_default");
            entity.Property(e => e.Label)
                .HasMaxLength(100)
                .HasColumnName("label");
            entity.Property(e => e.Latitude)
                .HasPrecision(9, 6)
                .HasColumnName("latitude");
            entity.Property(e => e.Line1).HasColumnName("line1");
            entity.Property(e => e.Line2).HasColumnName("line2");
            entity.Property(e => e.Longitude)
                .HasPrecision(9, 6)
                .HasColumnName("longitude");
            entity.Property(e => e.PostalCode)
                .HasMaxLength(20)
                .HasColumnName("postal_code");
            entity.Property(e => e.Region)
                .HasMaxLength(100)
                .HasColumnName("region");

            entity.HasOne(d => d.Company).WithMany(p => p.Addresses)
                .HasForeignKey(d => d.CompanyId)
                .HasConstraintName("addresses_company_id_fkey");
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("audit_logs_pkey");

            entity.ToTable("audit_logs");

            entity.HasIndex(e => new { e.ActorId, e.CreatedAt }, "ix_audit_logs_actor").IsDescending(false, true);

            entity.HasIndex(e => new { e.EntityType, e.EntityId, e.CreatedAt }, "ix_audit_logs_entity").IsDescending(false, false, true);

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.Action)
                .HasMaxLength(60)
                .HasColumnName("action");
            entity.Property(e => e.ActorId).HasColumnName("actor_id");
            entity.Property(e => e.Changes)
                .HasColumnType("jsonb")
                .HasColumnName("changes");
            entity.Property(e => e.CompanyId).HasColumnName("company_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.EntityId).HasColumnName("entity_id");
            entity.Property(e => e.EntityType)
                .HasMaxLength(60)
                .HasColumnName("entity_type");
            entity.Property(e => e.IpAddress).HasColumnName("ip_address");
            entity.Property(e => e.UserAgent).HasColumnName("user_agent");

            entity.HasOne(d => d.Actor).WithMany(p => p.AuditLogs)
                .HasForeignKey(d => d.ActorId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("audit_logs_actor_id_fkey");

            entity.HasOne(d => d.Company).WithMany(p => p.AuditLogs)
                .HasForeignKey(d => d.CompanyId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("audit_logs_company_id_fkey");
        });

        modelBuilder.Entity<Brand>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("brands_pkey");

            entity.ToTable("brands");

            entity.HasIndex(e => e.Name, "brands_name_key").IsUnique();

            entity.HasIndex(e => e.Slug, "brands_slug_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.LogoUrl).HasColumnName("logo_url");
            entity.Property(e => e.Name)
                .HasMaxLength(150)
                .HasColumnName("name");
            entity.Property(e => e.Slug)
                .HasMaxLength(150)
                .HasColumnName("slug");
        });

        modelBuilder.Entity<Cart>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("carts_pkey");

            entity.ToTable("carts");

            entity.HasIndex(e => new { e.RetailerId, e.DistributorId, e.CreatedBy }, "ux_carts_active")
                .IsUnique()
                .HasFilter("(status = 'active'::cart_status)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.CreatedBy).HasColumnName("created_by");
            entity.Property(e => e.DistributorId).HasColumnName("distributor_id");
            entity.Property(e => e.RetailerId).HasColumnName("retailer_id");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.CreatedByUser).WithMany(p => p.Carts)
                .HasForeignKey(d => d.CreatedBy)
                .HasConstraintName("carts_created_by_fkey");

            entity.HasOne(d => d.Distributor).WithMany(p => p.CartsAsDistributor)
                .HasForeignKey(d => d.DistributorId)
                .HasConstraintName("carts_distributor_id_fkey");

            entity.HasOne(d => d.Retailer).WithMany(p => p.CartsAsRetailer)
                .HasForeignKey(d => d.RetailerId)
                .HasConstraintName("carts_retailer_id_fkey");
        });

        modelBuilder.Entity<CartItem>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("cart_items_pkey");

            entity.ToTable("cart_items");

            entity.HasIndex(e => new { e.CartId, e.ProductId }, "cart_items_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.AddedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("added_at");
            entity.Property(e => e.CartId).HasColumnName("cart_id");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.Quantity)
                .HasPrecision(12, 3)
                .HasColumnName("quantity");
            entity.Property(e => e.UnitPrice)
                .HasPrecision(14, 4)
                .HasColumnName("unit_price");

            entity.HasOne(d => d.Cart).WithMany(p => p.CartItems)
                .HasForeignKey(d => d.CartId)
                .HasConstraintName("cart_items_cart_id_fkey");

            entity.HasOne(d => d.Product).WithMany(p => p.CartItems)
                .HasForeignKey(d => d.ProductId)
                .HasConstraintName("cart_items_product_id_fkey");
        });

        modelBuilder.Entity<Category>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("categories_pkey");

            entity.ToTable("categories");

            entity.HasIndex(e => e.Slug, "categories_slug_key").IsUnique();

            entity.HasIndex(e => e.ParentId, "ix_categories_parent");

            entity.HasIndex(e => e.Path, "ix_categories_path").HasOperators(new[] { "text_pattern_ops" });

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.IconUrl).HasColumnName("icon_url");
            entity.Property(e => e.IsActive)
                .HasColumnName("is_active");
            entity.Property(e => e.Name)
                .HasMaxLength(150)
                .HasColumnName("name");
            entity.Property(e => e.NameEn)
                .HasMaxLength(150)
                .HasColumnName("name_en");
            entity.Property(e => e.ParentId).HasColumnName("parent_id");
            entity.Property(e => e.Path).HasColumnName("path");
            entity.Property(e => e.Slug)
                .HasMaxLength(150)
                .HasColumnName("slug");
            entity.Property(e => e.SortOrder)
                .HasDefaultValue((short)0)
                .HasColumnName("sort_order");

            entity.HasOne(d => d.Parent).WithMany(p => p.Children)
                .HasForeignKey(d => d.ParentId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("categories_parent_id_fkey");
        });

        modelBuilder.Entity<Company>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("companies_pkey");

            entity.ToTable("companies");

            entity.HasIndex(e => e.TaxId, "companies_tax_id_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.ApprovedAt).HasColumnName("approved_at");
            entity.Property(e => e.BankAccount)
                .HasMaxLength(34)
                .HasColumnName("bank_account");
            entity.Property(e => e.BrandName)
                .HasMaxLength(255)
                .HasColumnName("brand_name");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.DeletedAt).HasColumnName("deleted_at");
            entity.Property(e => e.Email)
                .HasColumnType("citext")
                .HasColumnName("email");
            entity.Property(e => e.LegalAddress).HasColumnName("legal_address");
            entity.Property(e => e.LegalName)
                .HasMaxLength(255)
                .HasColumnName("legal_name");
            entity.Property(e => e.LogoUrl).HasColumnName("logo_url");
            entity.Property(e => e.Phone)
                .HasMaxLength(32)
                .HasColumnName("phone");
            entity.Property(e => e.TaxId)
                .HasMaxLength(16)
                .HasColumnName("tax_id");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");
            entity.Property(e => e.VatPayer)
                .HasColumnName("vat_payer");
        });

        modelBuilder.Entity<IntegrationConnection>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("integration_connections_pkey");

            entity.ToTable("integration_connections");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.BaseUrl).HasColumnName("base_url");
            entity.Property(e => e.CompanyId).HasColumnName("company_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.CredentialsEncrypted).HasColumnName("credentials_encrypted");
            entity.Property(e => e.IsActive)
                .HasColumnName("is_active");
            entity.Property(e => e.LastSyncAt).HasColumnName("last_sync_at");
            entity.Property(e => e.Settings)
                .HasDefaultValueSql("'{}'::jsonb")
                .HasColumnType("jsonb")
                .HasColumnName("settings");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.Company).WithMany(p => p.IntegrationConnections)
                .HasForeignKey(d => d.CompanyId)
                .HasConstraintName("integration_connections_company_id_fkey");
        });

        modelBuilder.Entity<IntegrationSyncRun>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("integration_sync_runs_pkey");

            entity.ToTable("integration_sync_runs");

            entity.HasIndex(e => new { e.ConnectionId, e.StartedAt }, "ix_sync_runs_connection").IsDescending(false, true);

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.ConnectionId).HasColumnName("connection_id");
            entity.Property(e => e.ErrorMessage).HasColumnName("error_message");
            entity.Property(e => e.FinishedAt).HasColumnName("finished_at");
            entity.Property(e => e.RecordsFailed)
                .HasDefaultValue(0)
                .HasColumnName("records_failed");
            entity.Property(e => e.RecordsProcessed)
                .HasDefaultValue(0)
                .HasColumnName("records_processed");
            entity.Property(e => e.StartedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("started_at");

            entity.HasOne(d => d.Connection).WithMany(p => p.IntegrationSyncRuns)
                .HasForeignKey(d => d.ConnectionId)
                .HasConstraintName("integration_sync_runs_connection_id_fkey");
        });

        modelBuilder.Entity<Inventory>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("inventory_pkey");

            entity.ToTable("inventory");

            entity.HasIndex(e => new { e.WarehouseId, e.ProductId }, "inventory_key").IsUnique();

            entity.HasIndex(e => e.ProductId, "ix_inventory_product");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.LastSyncedAt).HasColumnName("last_synced_at");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.QuantityAvailable)
                .HasPrecision(14, 3)
                .HasComputedColumnSql("(quantity_on_hand - quantity_reserved)", true)
                .HasColumnName("quantity_available");
            entity.Property(e => e.QuantityOnHand)
                .HasPrecision(14, 3)
                .HasColumnName("quantity_on_hand");
            entity.Property(e => e.QuantityReserved)
                .HasPrecision(14, 3)
                .HasColumnName("quantity_reserved");
            entity.Property(e => e.ReorderLevel)
                .HasPrecision(14, 3)
                .HasColumnName("reorder_level");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");
            entity.Property(e => e.WarehouseId).HasColumnName("warehouse_id");

            entity.HasOne(d => d.Product).WithMany(p => p.Inventories)
                .HasForeignKey(d => d.ProductId)
                .HasConstraintName("inventory_product_id_fkey");

            entity.HasOne(d => d.Warehouse).WithMany(p => p.Inventories)
                .HasForeignKey(d => d.WarehouseId)
                .HasConstraintName("inventory_warehouse_id_fkey");
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("notifications_pkey");

            entity.ToTable("notifications");

            entity.HasIndex(e => new { e.UserId, e.CreatedAt }, "ix_notifications_unread")
                .IsDescending(false, true)
                .HasFilter("(read_at IS NULL)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.Body).HasColumnName("body");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Payload)
                .HasDefaultValueSql("'{}'::jsonb")
                .HasColumnType("jsonb")
                .HasColumnName("payload");
            entity.Property(e => e.ReadAt).HasColumnName("read_at");
            entity.Property(e => e.Title)
                .HasMaxLength(200)
                .HasColumnName("title");
            entity.Property(e => e.Type)
                .HasMaxLength(60)
                .HasColumnName("type");
            entity.Property(e => e.UserId).HasColumnName("user_id");

            entity.HasOne(d => d.User).WithMany(p => p.Notifications)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("notifications_user_id_fkey");
        });

        modelBuilder.Entity<Order>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("orders_pkey");

            entity.ToTable("orders");

            entity.HasIndex(e => e.DueDate, "ix_orders_due").HasFilter("(payment_status <> 'paid'::payment_status)");

            entity.HasIndex(e => e.OrderNumber, "orders_order_number_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.CancelReason).HasColumnName("cancel_reason");
            entity.Property(e => e.CancelledAt).HasColumnName("cancelled_at");
            entity.Property(e => e.ConfirmedAt).HasColumnName("confirmed_at");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Currency)
                .HasMaxLength(3)
                .HasDefaultValueSql("'GEL'::bpchar")
                .IsFixedLength()
                .HasColumnName("currency");
            entity.Property(e => e.CustomerNote).HasColumnName("customer_note");
            entity.Property(e => e.DeliveredAt).HasColumnName("delivered_at");
            entity.Property(e => e.DeliveryAddressId).HasColumnName("delivery_address_id");
            entity.Property(e => e.DiscountTotal)
                .HasPrecision(14, 2)
                .HasColumnName("discount_total");
            entity.Property(e => e.DistributorId).HasColumnName("distributor_id");
            entity.Property(e => e.DueDate).HasColumnName("due_date");
            entity.Property(e => e.InternalNote).HasColumnName("internal_note");
            entity.Property(e => e.OrderNumber)
                .HasMaxLength(32)
                .HasColumnName("order_number");
            entity.Property(e => e.PaymentTermDays)
                .HasDefaultValue((short)0)
                .HasColumnName("payment_term_days");
            entity.Property(e => e.PlacedAt).HasColumnName("placed_at");
            entity.Property(e => e.PlacedBy).HasColumnName("placed_by");
            entity.Property(e => e.RequestedDeliveryDate).HasColumnName("requested_delivery_date");
            entity.Property(e => e.RetailerId).HasColumnName("retailer_id");
            entity.Property(e => e.ShippedAt).HasColumnName("shipped_at");
            entity.Property(e => e.Subtotal)
                .HasPrecision(14, 2)
                .HasColumnName("subtotal");
            entity.Property(e => e.Total)
                .HasPrecision(14, 2)
                .HasColumnName("total");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");
            entity.Property(e => e.VatTotal)
                .HasPrecision(14, 2)
                .HasColumnName("vat_total");
            entity.Property(e => e.WarehouseId).HasColumnName("warehouse_id");

            entity.HasOne(d => d.DeliveryAddress).WithMany(p => p.Orders)
                .HasForeignKey(d => d.DeliveryAddressId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("orders_delivery_address_id_fkey");

            entity.HasOne(d => d.Distributor).WithMany(p => p.OrdersAsDistributor)
                .HasForeignKey(d => d.DistributorId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("orders_distributor_id_fkey");

            entity.HasOne(d => d.PlacedByUser).WithMany(p => p.Orders)
                .HasForeignKey(d => d.PlacedBy)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("orders_placed_by_fkey");

            entity.HasOne(d => d.Retailer).WithMany(p => p.OrdersAsRetailer)
                .HasForeignKey(d => d.RetailerId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("orders_retailer_id_fkey");

            entity.HasOne(d => d.Warehouse).WithMany(p => p.Orders)
                .HasForeignKey(d => d.WarehouseId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("orders_warehouse_id_fkey");
        });

        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("order_items_pkey");

            entity.ToTable("order_items");

            entity.HasIndex(e => e.OrderId, "ix_order_items_order");

            entity.HasIndex(e => e.ProductId, "ix_order_items_product");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.Barcode)
                .HasMaxLength(32)
                .HasColumnName("barcode");
            entity.Property(e => e.DiscountPercent)
                .HasPrecision(5, 2)
                .HasColumnName("discount_percent");
            entity.Property(e => e.LineNet)
                .HasPrecision(14, 2)
                .HasColumnName("line_net");
            entity.Property(e => e.LineTotal)
                .HasPrecision(14, 2)
                .HasColumnName("line_total");
            entity.Property(e => e.LineVat)
                .HasPrecision(14, 2)
                .HasColumnName("line_vat");
            entity.Property(e => e.OrderId).HasColumnName("order_id");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.ProductName)
                .HasMaxLength(255)
                .HasColumnName("product_name");
            entity.Property(e => e.Quantity)
                .HasPrecision(12, 3)
                .HasColumnName("quantity");
            entity.Property(e => e.Sku)
                .HasMaxLength(64)
                .HasColumnName("sku");
            entity.Property(e => e.UnitPrice)
                .HasPrecision(14, 4)
                .HasColumnName("unit_price");
            entity.Property(e => e.VatRate)
                .HasPrecision(5, 2)
                .HasColumnName("vat_rate");

            entity.HasOne(d => d.Order).WithMany(p => p.OrderItems)
                .HasForeignKey(d => d.OrderId)
                .HasConstraintName("order_items_order_id_fkey");

            entity.HasOne(d => d.Product).WithMany(p => p.OrderItems)
                .HasForeignKey(d => d.ProductId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("order_items_product_id_fkey");
        });

        modelBuilder.Entity<OrderStatusHistory>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("order_status_history_pkey");

            entity.ToTable("order_status_history");

            entity.HasIndex(e => new { e.OrderId, e.CreatedAt }, "ix_order_status_history_order");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.ChangedBy).HasColumnName("changed_by");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Note).HasColumnName("note");
            entity.Property(e => e.OrderId).HasColumnName("order_id");

            entity.HasOne(d => d.ChangedByUser).WithMany(p => p.OrderStatusHistories)
                .HasForeignKey(d => d.ChangedBy)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("order_status_history_changed_by_fkey");

            entity.HasOne(d => d.Order).WithMany(p => p.OrderStatusHistories)
                .HasForeignKey(d => d.OrderId)
                .HasConstraintName("order_status_history_order_id_fkey");
        });

        modelBuilder.Entity<Partnership>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("partnerships_pkey");

            entity.ToTable("partnerships");

            entity.HasIndex(e => new { e.DistributorId, e.RetailerId }, "partnerships_pair_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.ApprovedAt).HasColumnName("approved_at");
            entity.Property(e => e.ApprovedBy).HasColumnName("approved_by");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.CreditLimit)
                .HasPrecision(14, 2)
                .HasColumnName("credit_limit");
            entity.Property(e => e.DiscountPercent)
                .HasPrecision(5, 2)
                .HasColumnName("discount_percent");
            entity.Property(e => e.DistributorId).HasColumnName("distributor_id");
            entity.Property(e => e.Note).HasColumnName("note");
            entity.Property(e => e.PaymentTermDays)
                .HasDefaultValue((short)0)
                .HasColumnName("payment_term_days");
            entity.Property(e => e.PriceListId).HasColumnName("price_list_id");
            entity.Property(e => e.RequestedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("requested_at");
            entity.Property(e => e.RetailerId).HasColumnName("retailer_id");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.ApprovedByUser).WithMany(p => p.Partnerships)
                .HasForeignKey(d => d.ApprovedBy)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("partnerships_approved_by_fkey");

            entity.HasOne(d => d.Distributor).WithMany(p => p.PartnershipsAsDistributor)
                .HasForeignKey(d => d.DistributorId)
                .HasConstraintName("partnerships_distributor_id_fkey");

            entity.HasOne(d => d.PriceList).WithMany(p => p.Partnerships)
                .HasForeignKey(d => d.PriceListId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("partnerships_price_list_fk");

            entity.HasOne(d => d.Retailer).WithMany(p => p.PartnershipsAsRetailer)
                .HasForeignKey(d => d.RetailerId)
                .HasConstraintName("partnerships_retailer_id_fkey");
        });

        modelBuilder.Entity<Payment>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("payments_pkey");

            entity.ToTable("payments");

            entity.HasIndex(e => e.OrderId, "ix_payments_order");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.Amount)
                .HasPrecision(14, 2)
                .HasColumnName("amount");
            entity.Property(e => e.Note).HasColumnName("note");
            entity.Property(e => e.OrderId).HasColumnName("order_id");
            entity.Property(e => e.PaidAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("paid_at");
            entity.Property(e => e.RecordedBy).HasColumnName("recorded_by");
            entity.Property(e => e.Reference)
                .HasMaxLength(100)
                .HasColumnName("reference");

            entity.HasOne(d => d.Order).WithMany(p => p.Payments)
                .HasForeignKey(d => d.OrderId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("payments_order_id_fkey");

            entity.HasOne(d => d.RecordedByUser).WithMany(p => p.Payments)
                .HasForeignKey(d => d.RecordedBy)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("payments_recorded_by_fkey");
        });

        modelBuilder.Entity<Permission>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("permissions_pkey");

            entity.ToTable("permissions");

            entity.HasIndex(e => e.Code, "permissions_code_key").IsUnique();

            entity.Property(e => e.Id)
                .UseIdentityAlwaysColumn()
                .HasColumnName("id");
            entity.Property(e => e.Code)
                .HasMaxLength(100)
                .HasColumnName("code");
            entity.Property(e => e.Description).HasColumnName("description");
        });

        modelBuilder.Entity<PriceList>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("price_lists_pkey");

            entity.ToTable("price_lists");

            entity.HasIndex(e => new { e.DistributorId, e.Name }, "price_lists_name_key").IsUnique();

            entity.HasIndex(e => e.DistributorId, "ux_price_lists_one_default")
                .IsUnique()
                .HasFilter("(is_default AND is_active)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.Currency)
                .HasMaxLength(3)
                .HasDefaultValueSql("'GEL'::bpchar")
                .IsFixedLength()
                .HasColumnName("currency");
            entity.Property(e => e.DistributorId).HasColumnName("distributor_id");
            entity.Property(e => e.IsActive)
                .HasColumnName("is_active");
            entity.Property(e => e.IsDefault)
                .HasDefaultValue(false)
                .HasColumnName("is_default");
            entity.Property(e => e.Name)
                .HasMaxLength(150)
                .HasColumnName("name");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");
            entity.Property(e => e.ValidFrom).HasColumnName("valid_from");
            entity.Property(e => e.ValidTo).HasColumnName("valid_to");

            entity.HasOne(d => d.Distributor).WithMany(p => p.PriceLists)
                .HasForeignKey(d => d.DistributorId)
                .HasConstraintName("price_lists_distributor_id_fkey");
        });

        modelBuilder.Entity<PriceListItem>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("price_list_items_pkey");

            entity.ToTable("price_list_items");

            entity.HasIndex(e => e.ProductId, "ix_price_list_items_product");

            entity.HasIndex(e => new { e.PriceListId, e.ProductId, e.MinQuantity }, "price_list_items_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.MinQuantity)
                .HasPrecision(12, 3)
                .HasDefaultValueSql("1")
                .HasColumnName("min_quantity");
            entity.Property(e => e.PriceListId).HasColumnName("price_list_id");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.UnitPrice)
                .HasPrecision(14, 4)
                .HasColumnName("unit_price");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.PriceList).WithMany(p => p.PriceListItems)
                .HasForeignKey(d => d.PriceListId)
                .HasConstraintName("price_list_items_price_list_id_fkey");

            entity.HasOne(d => d.Product).WithMany(p => p.PriceListItems)
                .HasForeignKey(d => d.ProductId)
                .HasConstraintName("price_list_items_product_id_fkey");
        });

        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("products_pkey");

            entity.ToTable("products");

            entity.HasIndex(e => e.Barcode, "ix_products_barcode").HasFilter("(barcode IS NOT NULL)");

            entity.HasIndex(e => e.CategoryId, "ix_products_category").HasFilter("is_active");

            entity.HasIndex(e => e.DistributorId, "ix_products_distributor").HasFilter("(deleted_at IS NULL)");

            entity.HasIndex(e => new { e.DistributorId, e.Sku }, "products_sku_key").IsUnique();

            entity.HasIndex(e => new { e.DistributorId, e.ErpExternalId }, "ux_products_erp_id")
                .IsUnique()
                .HasFilter("(erp_external_id IS NOT NULL)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.Barcode)
                .HasMaxLength(32)
                .HasColumnName("barcode");
            entity.Property(e => e.BrandId).HasColumnName("brand_id");
            entity.Property(e => e.CategoryId).HasColumnName("category_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.DeletedAt).HasColumnName("deleted_at");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.DistributorId).HasColumnName("distributor_id");
            entity.Property(e => e.ErpExternalId)
                .HasMaxLength(64)
                .HasColumnName("erp_external_id");
            entity.Property(e => e.IsActive)
                .HasColumnName("is_active");
            entity.Property(e => e.MinOrderQty)
                .HasPrecision(12, 3)
                .HasDefaultValueSql("1")
                .HasColumnName("min_order_qty");
            entity.Property(e => e.Name)
                .HasMaxLength(255)
                .HasColumnName("name");
            entity.Property(e => e.NameEn)
                .HasMaxLength(255)
                .HasColumnName("name_en");
            entity.Property(e => e.Sku)
                .HasMaxLength(64)
                .HasColumnName("sku");
            entity.Property(e => e.UnitsPerCase)
                .HasDefaultValue(1)
                .HasColumnName("units_per_case");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");
            entity.Property(e => e.VatRate)
                .HasPrecision(5, 2)
                .HasDefaultValueSql("18.00")
                .HasColumnName("vat_rate");
            entity.Property(e => e.WeightGrams).HasColumnName("weight_grams");

            entity.HasOne(d => d.Brand).WithMany(p => p.Products)
                .HasForeignKey(d => d.BrandId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("products_brand_id_fkey");

            entity.HasOne(d => d.Category).WithMany(p => p.Products)
                .HasForeignKey(d => d.CategoryId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("products_category_id_fkey");

            entity.HasOne(d => d.Distributor).WithMany(p => p.Products)
                .HasForeignKey(d => d.DistributorId)
                .HasConstraintName("products_distributor_id_fkey");
        });

        modelBuilder.Entity<ProductImage>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("product_images_pkey");

            entity.ToTable("product_images");

            entity.HasIndex(e => e.ProductId, "ux_product_images_primary")
                .IsUnique()
                .HasFilter("is_primary");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.AltText)
                .HasMaxLength(255)
                .HasColumnName("alt_text");
            entity.Property(e => e.IsPrimary)
                .HasDefaultValue(false)
                .HasColumnName("is_primary");
            entity.Property(e => e.ProductId).HasColumnName("product_id");
            entity.Property(e => e.SortOrder)
                .HasDefaultValue((short)0)
                .HasColumnName("sort_order");
            entity.Property(e => e.Url).HasColumnName("url");

            entity.HasOne(d => d.Product).WithMany(p => p.ProductImages)
                .HasForeignKey(d => d.ProductId)
                .HasConstraintName("product_images_product_id_fkey");
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("refresh_tokens_pkey");

            entity.ToTable("refresh_tokens");

            entity.HasIndex(e => e.ExpiresAt, "ix_refresh_tokens_expires");

            entity.HasIndex(e => e.FamilyId, "ix_refresh_tokens_family");

            entity.HasIndex(e => e.UserId, "ix_refresh_tokens_user_active").HasFilter("(revoked_at IS NULL)");

            entity.HasIndex(e => e.TokenHash, "refresh_tokens_token_hash_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.DeviceLabel)
                .HasMaxLength(120)
                .HasColumnName("device_label");
            entity.Property(e => e.ExpiresAt).HasColumnName("expires_at");
            entity.Property(e => e.FamilyId).HasColumnName("family_id");
            entity.Property(e => e.IpAddress).HasColumnName("ip_address");
            entity.Property(e => e.IssuedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("issued_at");
            entity.Property(e => e.ReplacedById).HasColumnName("replaced_by_id");
            entity.Property(e => e.RevokedAt).HasColumnName("revoked_at");
            entity.Property(e => e.TokenHash).HasColumnName("token_hash");
            entity.Property(e => e.UserAgent).HasColumnName("user_agent");
            entity.Property(e => e.UserId).HasColumnName("user_id");

            entity.HasOne(d => d.ReplacedBy).WithMany(p => p.PreviousTokens)
                .HasForeignKey(d => d.ReplacedById)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("refresh_tokens_replaced_by_id_fkey");

            entity.HasOne(d => d.User).WithMany(p => p.RefreshTokens)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("refresh_tokens_user_id_fkey");
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("roles_pkey");

            entity.ToTable("roles");

            entity.HasIndex(e => e.Code, "roles_code_key").IsUnique();

            entity.Property(e => e.Id)
                .UseIdentityAlwaysColumn()
                .HasColumnName("id");
            entity.Property(e => e.Code)
                .HasMaxLength(50)
                .HasColumnName("code");
            entity.Property(e => e.Description).HasColumnName("description");
            entity.Property(e => e.IsSystem)
                .HasDefaultValue(false)
                .HasColumnName("is_system");
            entity.Property(e => e.Name)
                .HasMaxLength(100)
                .HasColumnName("name");

            entity.HasMany(d => d.Permissions).WithMany(p => p.Roles)
                .UsingEntity<Dictionary<string, object>>(
                    "RolePermission",
                    r => r.HasOne<Permission>().WithMany()
                        .HasForeignKey("PermissionId")
                        .HasConstraintName("role_permissions_permission_id_fkey"),
                    l => l.HasOne<Role>().WithMany()
                        .HasForeignKey("RoleId")
                        .HasConstraintName("role_permissions_role_id_fkey"),
                    j =>
                    {
                        j.HasKey("RoleId", "PermissionId").HasName("role_permissions_pkey");
                        j.ToTable("role_permissions");
                        j.IndexerProperty<short>("RoleId").HasColumnName("role_id");
                        j.IndexerProperty<short>("PermissionId").HasColumnName("permission_id");
                    });
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("users_pkey");

            entity.ToTable("users");

            entity.HasIndex(e => e.CompanyId, "ix_users_company").HasFilter("(deleted_at IS NULL)");

            entity.HasIndex(e => e.Email, "ux_users_email")
                .IsUnique()
                .HasFilter("(deleted_at IS NULL)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.CompanyId).HasColumnName("company_id");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.DeletedAt).HasColumnName("deleted_at");
            entity.Property(e => e.Email)
                .HasColumnType("citext")
                .HasColumnName("email");
            entity.Property(e => e.EmailConfirmedAt).HasColumnName("email_confirmed_at");
            entity.Property(e => e.FailedLoginAttempts)
                .HasDefaultValue((short)0)
                .HasColumnName("failed_login_attempts");
            entity.Property(e => e.FirstName)
                .HasMaxLength(100)
                .HasColumnName("first_name");
            entity.Property(e => e.IsActive)
                .HasColumnName("is_active");
            entity.Property(e => e.LastLoginAt).HasColumnName("last_login_at");
            entity.Property(e => e.LastName)
                .HasMaxLength(100)
                .HasColumnName("last_name");
            entity.Property(e => e.LockedUntil).HasColumnName("locked_until");
            entity.Property(e => e.PasswordHash).HasColumnName("password_hash");
            entity.Property(e => e.Phone)
                .HasMaxLength(32)
                .HasColumnName("phone");
            entity.Property(e => e.SecurityStamp)
                .HasDefaultValueSql("gen_random_uuid()")
                .HasColumnName("security_stamp");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");

            entity.HasOne(d => d.Company).WithMany(p => p.Users)
                .HasForeignKey(d => d.CompanyId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("users_company_id_fkey");
        });

        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.HasKey(e => new { e.UserId, e.RoleId }).HasName("user_roles_pkey");

            entity.ToTable("user_roles");

            entity.Property(e => e.UserId).HasColumnName("user_id");
            entity.Property(e => e.RoleId).HasColumnName("role_id");
            entity.Property(e => e.GrantedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("granted_at");
            entity.Property(e => e.GrantedBy).HasColumnName("granted_by");

            entity.HasOne(d => d.GrantedByUser).WithMany(p => p.RolesGranted)
                .HasForeignKey(d => d.GrantedBy)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("user_roles_granted_by_fkey");

            entity.HasOne(d => d.Role).WithMany(p => p.UserRoles)
                .HasForeignKey(d => d.RoleId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("user_roles_role_id_fkey");

            entity.HasOne(d => d.User).WithMany(p => p.UserRoles)
                .HasForeignKey(d => d.UserId)
                .HasConstraintName("user_roles_user_id_fkey");
        });

        modelBuilder.Entity<Warehouse>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("warehouses_pkey");

            entity.ToTable("warehouses");

            entity.HasIndex(e => new { e.DistributorId, e.Name }, "warehouses_name_key").IsUnique();

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.Address).HasColumnName("address");
            entity.Property(e => e.City)
                .HasMaxLength(100)
                .HasColumnName("city");
            entity.Property(e => e.DistributorId).HasColumnName("distributor_id");
            entity.Property(e => e.ErpExternalId)
                .HasMaxLength(64)
                .HasColumnName("erp_external_id");
            entity.Property(e => e.IsActive)
                .HasColumnName("is_active");
            entity.Property(e => e.Name)
                .HasMaxLength(150)
                .HasColumnName("name");

            entity.HasOne(d => d.Distributor).WithMany(p => p.Warehouses)
                .HasForeignKey(d => d.DistributorId)
                .HasConstraintName("warehouses_distributor_id_fkey");
        });

        modelBuilder.Entity<Waybill>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("waybills_pkey");

            entity.ToTable("waybills");

            entity.HasIndex(e => e.OrderId, "ix_waybills_order");

            entity.HasIndex(e => e.RsWaybillId, "ux_waybills_rs_id")
                .IsUnique()
                .HasFilter("(rs_waybill_id IS NOT NULL)");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.ActivatedAt).HasColumnName("activated_at");
            entity.Property(e => e.BuyerTaxId)
                .HasMaxLength(16)
                .HasColumnName("buyer_tax_id");
            entity.Property(e => e.CarNumber)
                .HasMaxLength(20)
                .HasColumnName("car_number");
            entity.Property(e => e.ClosedAt).HasColumnName("closed_at");
            entity.Property(e => e.CreatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("created_at");
            entity.Property(e => e.DriverName)
                .HasMaxLength(150)
                .HasColumnName("driver_name");
            entity.Property(e => e.DriverTaxId)
                .HasMaxLength(16)
                .HasColumnName("driver_tax_id");
            entity.Property(e => e.EndAddress).HasColumnName("end_address");
            entity.Property(e => e.ErrorMessage).HasColumnName("error_message");
            entity.Property(e => e.OrderId).HasColumnName("order_id");
            entity.Property(e => e.RequestPayload)
                .HasColumnType("jsonb")
                .HasColumnName("request_payload");
            entity.Property(e => e.ResponsePayload)
                .HasColumnType("jsonb")
                .HasColumnName("response_payload");
            entity.Property(e => e.RsWaybillId).HasColumnName("rs_waybill_id");
            entity.Property(e => e.SellerTaxId)
                .HasMaxLength(16)
                .HasColumnName("seller_tax_id");
            entity.Property(e => e.StartAddress).HasColumnName("start_address");
            entity.Property(e => e.TransportCost)
                .HasPrecision(14, 2)
                .HasColumnName("transport_cost");
            entity.Property(e => e.UpdatedAt)
                .HasDefaultValueSql("now()")
                .HasColumnName("updated_at");
            entity.Property(e => e.WaybillNumber)
                .HasMaxLength(50)
                .HasColumnName("waybill_number");
            entity.Property(e => e.WaybillType).HasColumnName("waybill_type");

            entity.HasOne(d => d.Order).WithMany(p => p.Waybills)
                .HasForeignKey(d => d.OrderId)
                .OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("waybills_order_id_fkey");
        });

        modelBuilder.Entity<WaybillItem>(entity =>
        {
            entity.HasKey(e => e.Id).HasName("waybill_items_pkey");

            entity.ToTable("waybill_items");

            entity.HasIndex(e => e.WaybillId, "ix_waybill_items_waybill");

            entity.Property(e => e.Id)
                .HasDefaultValueSql("uuidv7()")
                .HasColumnName("id");
            entity.Property(e => e.Amount)
                .HasPrecision(14, 2)
                .HasColumnName("amount");
            entity.Property(e => e.Barcode)
                .HasMaxLength(32)
                .HasColumnName("barcode");
            entity.Property(e => e.Name)
                .HasMaxLength(255)
                .HasColumnName("name");
            entity.Property(e => e.OrderItemId).HasColumnName("order_item_id");
            entity.Property(e => e.Quantity)
                .HasPrecision(12, 3)
                .HasColumnName("quantity");
            entity.Property(e => e.RsGoodsId).HasColumnName("rs_goods_id");
            entity.Property(e => e.Unit)
                .HasMaxLength(20)
                .HasColumnName("unit");
            entity.Property(e => e.UnitPrice)
                .HasPrecision(14, 4)
                .HasColumnName("unit_price");
            entity.Property(e => e.WaybillId).HasColumnName("waybill_id");

            entity.HasOne(d => d.OrderItem).WithMany(p => p.WaybillItems)
                .HasForeignKey(d => d.OrderItemId)
                .OnDelete(DeleteBehavior.SetNull)
                .HasConstraintName("waybill_items_order_item_id_fkey");

            entity.HasOne(d => d.Waybill).WithMany(p => p.WaybillItems)
                .HasForeignKey(d => d.WaybillId)
                .HasConstraintName("waybill_items_waybill_id_fkey");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
