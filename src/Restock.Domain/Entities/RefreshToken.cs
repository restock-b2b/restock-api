using System;
using System.Collections.Generic;
using System.Net;

using Restock.Domain.Enums;

namespace Restock.Domain.Entities;

public partial class RefreshToken
{
    public Guid Id { get; set; }

    public RevokeReason? RevokedReason { get; set; }

    public Guid UserId { get; set; }

    public byte[] TokenHash { get; set; } = null!;

    public Guid FamilyId { get; set; }

    public DateTime IssuedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    public Guid? ReplacedById { get; set; }

    public string? UserAgent { get; set; }

    public IPAddress? IpAddress { get; set; }

    public string? DeviceLabel { get; set; }

    public virtual ICollection<RefreshToken> PreviousTokens { get; set; } = new List<RefreshToken>();

    public virtual RefreshToken? ReplacedBy { get; set; }

    public virtual User User { get; set; } = null!;
}
