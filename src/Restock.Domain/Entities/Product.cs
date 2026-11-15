using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class Product
{
    public Guid Id { get; set; }

    public UnitOfMeasure Unit { get; set; }

    public Guid DistributorId { get; set; }

    public Guid CategoryId { get; set; }

    public Guid? BrandId { get; set; }

    public string Sku { get; set; } = null!;

    public string? Barcode { get; set; }

    public string Name { get; set; } = null!;

    public string? NameEn { get; set; }

    public string? Description { get; set; }

    public int UnitsPerCase { get; set; }

    public decimal MinOrderQty { get; set; }

    public int? WeightGrams { get; set; }

    public decimal VatRate { get; set; }

    public bool IsActive { get; set; } = true;

    public string? ErpExternalId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }

    public virtual Brand? Brand { get; set; }

    public virtual ICollection<CartItem> CartItems { get; set; } = new List<CartItem>();

    public virtual Category Category { get; set; } = null!;

    public virtual Company Distributor { get; set; } = null!;

    public virtual ICollection<Inventory> Inventories { get; set; } = new List<Inventory>();

    public virtual ICollection<OrderItem> OrderItems { get; set; } = new List<OrderItem>();

    public virtual ICollection<PriceListItem> PriceListItems { get; set; } = new List<PriceListItem>();

    public virtual ICollection<ProductImage> ProductImages { get; set; } = new List<ProductImage>();
}
