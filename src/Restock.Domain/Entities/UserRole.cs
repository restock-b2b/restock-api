using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class UserRole
{
    public Guid UserId { get; set; }

    public short RoleId { get; set; }

    public DateTime GrantedAt { get; set; }

    public Guid? GrantedBy { get; set; }

    public virtual User? GrantedByUser { get; set; }

    public virtual Role Role { get; set; } = null!;

    public virtual User User { get; set; } = null!;
}
