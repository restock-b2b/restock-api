using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class Company
{
    public Guid Id { get; set; }

    public CompanyType Type { get; set; }

    public CompanyStatus Status { get; set; }

    public string LegalName { get; set; } = null!;

    public string? BrandName { get; set; }

    public string TaxId { get; set; } = null!;

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? LegalAddress { get; set; }

    public string? BankAccount { get; set; }

    public string? LogoUrl { get; set; }

    public bool VatPayer { get; set; } = true;

    public DateTime? ApprovedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }

    public virtual ICollection<Address> Addresses { get; set; } = new List<Address>();

    public virtual ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();

    public virtual ICollection<Cart> CartsAsDistributor { get; set; } = new List<Cart>();

    public virtual ICollection<Cart> CartsAsRetailer { get; set; } = new List<Cart>();

    public virtual ICollection<IntegrationConnection> IntegrationConnections { get; set; } = new List<IntegrationConnection>();

    public virtual ICollection<Order> OrdersAsDistributor { get; set; } = new List<Order>();

    public virtual ICollection<Order> OrdersAsRetailer { get; set; } = new List<Order>();

    public virtual ICollection<Partnership> PartnershipsAsDistributor { get; set; } = new List<Partnership>();

    public virtual ICollection<Partnership> PartnershipsAsRetailer { get; set; } = new List<Partnership>();

    public virtual ICollection<PriceList> PriceLists { get; set; } = new List<PriceList>();

    public virtual ICollection<Product> Products { get; set; } = new List<Product>();

    public virtual ICollection<User> Users { get; set; } = new List<User>();

    public virtual ICollection<Warehouse> Warehouses { get; set; } = new List<Warehouse>();
}
