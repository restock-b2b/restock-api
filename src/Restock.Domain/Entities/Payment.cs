using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class Payment
{
    public Guid Id { get; set; }

    public PaymentMethod Method { get; set; }

    public Guid OrderId { get; set; }

    public decimal Amount { get; set; }

    public string? Reference { get; set; }

    public DateTime PaidAt { get; set; }

    public Guid? RecordedBy { get; set; }

    public string? Note { get; set; }

    public virtual Order Order { get; set; } = null!;

    public virtual User? RecordedByUser { get; set; }
}
