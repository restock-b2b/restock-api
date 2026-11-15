using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class Cart
{
    public Guid Id { get; set; }

    public CartStatus Status { get; set; }

    public Guid RetailerId { get; set; }

    public Guid DistributorId { get; set; }

    public Guid CreatedBy { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual ICollection<CartItem> CartItems { get; set; } = new List<CartItem>();

    public virtual User CreatedByUser { get; set; } = null!;

    public virtual Company Distributor { get; set; } = null!;

    public virtual Company Retailer { get; set; } = null!;
}
