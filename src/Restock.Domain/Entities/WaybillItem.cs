using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class WaybillItem
{
    public Guid Id { get; set; }

    public Guid WaybillId { get; set; }

    public Guid? OrderItemId { get; set; }

    public long? RsGoodsId { get; set; }

    public string Name { get; set; } = null!;

    public string Unit { get; set; } = null!;

    public string? Barcode { get; set; }

    public decimal Quantity { get; set; }

    public decimal UnitPrice { get; set; }

    public decimal Amount { get; set; }

    public virtual OrderItem? OrderItem { get; set; }

    public virtual Waybill Waybill { get; set; } = null!;
}
