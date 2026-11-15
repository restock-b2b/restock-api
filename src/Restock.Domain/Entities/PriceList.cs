using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class PriceList
{
    public Guid Id { get; set; }

    public Guid DistributorId { get; set; }

    public string Name { get; set; } = null!;

    public string Currency { get; set; } = null!;

    public bool IsDefault { get; set; }

    public DateOnly? ValidFrom { get; set; }

    public DateOnly? ValidTo { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Company Distributor { get; set; } = null!;

    public virtual ICollection<Partnership> Partnerships { get; set; } = new List<Partnership>();

    public virtual ICollection<PriceListItem> PriceListItems { get; set; } = new List<PriceListItem>();
}
