using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class PriceListItem
{
    public Guid Id { get; set; }

    public Guid PriceListId { get; set; }

    public Guid ProductId { get; set; }

    public decimal MinQuantity { get; set; }

    public decimal UnitPrice { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual PriceList PriceList { get; set; } = null!;

    public virtual Product Product { get; set; } = null!;
}
