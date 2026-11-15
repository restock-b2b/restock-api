using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class Warehouse
{
    public Guid Id { get; set; }

    public Guid DistributorId { get; set; }

    public string Name { get; set; } = null!;

    public string? Address { get; set; }

    public string? City { get; set; }

    public string? ErpExternalId { get; set; }

    public bool IsActive { get; set; } = true;

    public virtual Company Distributor { get; set; } = null!;

    public virtual ICollection<Inventory> Inventories { get; set; } = new List<Inventory>();

    public virtual ICollection<Order> Orders { get; set; } = new List<Order>();
}
