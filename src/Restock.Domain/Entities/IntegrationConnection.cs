using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class IntegrationConnection
{
    public Guid Id { get; set; }

    public IntegrationProvider Provider { get; set; }

    public Guid CompanyId { get; set; }

    public string? BaseUrl { get; set; }

    public byte[] CredentialsEncrypted { get; set; } = null!;

    public string Settings { get; set; } = null!;

    public bool IsActive { get; set; } = true;

    public DateTime? LastSyncAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Company Company { get; set; } = null!;

    public virtual ICollection<IntegrationSyncRun> IntegrationSyncRuns { get; set; } = new List<IntegrationSyncRun>();
}
