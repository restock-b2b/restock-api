using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class Order
{
    public Guid Id { get; set; }

    public OrderStatus Status { get; set; }

    public PaymentStatus PaymentStatus { get; set; }

    public string OrderNumber { get; set; } = null!;

    public Guid RetailerId { get; set; }

    public Guid DistributorId { get; set; }

    public Guid? PlacedBy { get; set; }

    public Guid? DeliveryAddressId { get; set; }

    public Guid? WarehouseId { get; set; }

    public string Currency { get; set; } = null!;

    public decimal Subtotal { get; set; }

    public decimal DiscountTotal { get; set; }

    public decimal VatTotal { get; set; }

    public decimal Total { get; set; }

    public short PaymentTermDays { get; set; }

    public DateOnly? DueDate { get; set; }

    public DateOnly? RequestedDeliveryDate { get; set; }

    public string? CustomerNote { get; set; }

    public string? InternalNote { get; set; }

    public DateTime? PlacedAt { get; set; }

    public DateTime? ConfirmedAt { get; set; }

    public DateTime? ShippedAt { get; set; }

    public DateTime? DeliveredAt { get; set; }

    public DateTime? CancelledAt { get; set; }

    public string? CancelReason { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Address? DeliveryAddress { get; set; }

    public virtual Company Distributor { get; set; } = null!;

    public virtual ICollection<OrderItem> OrderItems { get; set; } = new List<OrderItem>();

    public virtual ICollection<OrderStatusHistory> OrderStatusHistories { get; set; } = new List<OrderStatusHistory>();

    public virtual ICollection<Payment> Payments { get; set; } = new List<Payment>();

    public virtual User? PlacedByUser { get; set; }

    public virtual Company Retailer { get; set; } = null!;

    public virtual Warehouse? Warehouse { get; set; }

    public virtual ICollection<Waybill> Waybills { get; set; } = new List<Waybill>();
}
