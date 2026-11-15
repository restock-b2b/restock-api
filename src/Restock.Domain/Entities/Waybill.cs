using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class Waybill
{
    public Guid Id { get; set; }

    public WaybillStatus Status { get; set; }

    public Guid OrderId { get; set; }

    public long? RsWaybillId { get; set; }

    public string? WaybillNumber { get; set; }

    public short? WaybillType { get; set; }

    public string SellerTaxId { get; set; } = null!;

    public string BuyerTaxId { get; set; } = null!;

    public string? StartAddress { get; set; }

    public string? EndAddress { get; set; }

    public string? DriverName { get; set; }

    public string? DriverTaxId { get; set; }

    public string? CarNumber { get; set; }

    public decimal TransportCost { get; set; }

    public DateTime? ActivatedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public string? RequestPayload { get; set; }

    public string? ResponsePayload { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Order Order { get; set; } = null!;

    public virtual ICollection<WaybillItem> WaybillItems { get; set; } = new List<WaybillItem>();
}
