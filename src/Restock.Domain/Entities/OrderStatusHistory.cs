using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class OrderStatusHistory
{
    public Guid Id { get; set; }

    public OrderStatus? FromStatus { get; set; }

    public OrderStatus ToStatus { get; set; }

    public Guid OrderId { get; set; }

    public Guid? ChangedBy { get; set; }

    public string? Note { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual User? ChangedByUser { get; set; }

    public virtual Order Order { get; set; } = null!;
}
