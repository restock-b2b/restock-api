using System;
using System.Collections.Generic;
using System.Net;

namespace Restock.Domain.Entities;

public partial class AuditLog
{
    public Guid Id { get; set; }

    public Guid? ActorId { get; set; }

    public Guid? CompanyId { get; set; }

    public string Action { get; set; } = null!;

    public string EntityType { get; set; } = null!;

    public Guid? EntityId { get; set; }

    public string? Changes { get; set; }

    public IPAddress? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual User? Actor { get; set; }

    public virtual Company? Company { get; set; }
}
