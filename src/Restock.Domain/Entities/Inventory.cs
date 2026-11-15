using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class Inventory
{
    public Guid Id { get; set; }

    public Guid WarehouseId { get; set; }

    public Guid ProductId { get; set; }

    public decimal QuantityOnHand { get; set; }

    public decimal QuantityReserved { get; set; }

    public decimal? QuantityAvailable { get; set; }

    public decimal? ReorderLevel { get; set; }

    public DateTime? LastSyncedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Product Product { get; set; } = null!;

    public virtual Warehouse Warehouse { get; set; } = null!;
}
