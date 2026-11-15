using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class Partnership
{
    public Guid Id { get; set; }

    public PartnershipStatus Status { get; set; }

    public Guid DistributorId { get; set; }

    public Guid RetailerId { get; set; }

    public Guid? PriceListId { get; set; }

    public decimal CreditLimit { get; set; }

    public short PaymentTermDays { get; set; }

    public decimal DiscountPercent { get; set; }

    public DateTime RequestedAt { get; set; }

    public DateTime? ApprovedAt { get; set; }

    public Guid? ApprovedBy { get; set; }

    public string? Note { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual User? ApprovedByUser { get; set; }

    public virtual Company Distributor { get; set; } = null!;

    public virtual PriceList? PriceList { get; set; }

    public virtual Company Retailer { get; set; } = null!;
}
