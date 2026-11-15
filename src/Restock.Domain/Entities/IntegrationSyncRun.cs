using System;
using System.Collections.Generic;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class IntegrationSyncRun
{
    public Guid Id { get; set; }

    public SyncEntity Entity { get; set; }

    public SyncStatus Status { get; set; }

    public Guid ConnectionId { get; set; }

    public DateTime StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    public int RecordsProcessed { get; set; }

    public int RecordsFailed { get; set; }

    public string? ErrorMessage { get; set; }

    public virtual IntegrationConnection Connection { get; set; } = null!;
}
