using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class OrderItem
{
    public Guid Id { get; set; }

    public UnitOfMeasure Unit { get; set; }

    public Guid OrderId { get; set; }

    public Guid? ProductId { get; set; }

    public string ProductName { get; set; } = null!;

    public string Sku { get; set; } = null!;

    public string? Barcode { get; set; }

    public decimal Quantity { get; set; }

    public decimal UnitPrice { get; set; }

    public decimal DiscountPercent { get; set; }

    public decimal VatRate { get; set; }

    public decimal LineNet { get; set; }

    public decimal LineVat { get; set; }

    public decimal LineTotal { get; set; }

    public virtual Order Order { get; set; } = null!;

    public virtual Product? Product { get; set; }

    public virtual ICollection<WaybillItem> WaybillItems { get; set; } = new List<WaybillItem>();
}
