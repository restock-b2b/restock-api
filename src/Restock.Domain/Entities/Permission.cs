using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class Permission
{
    public short Id { get; set; }

    public string Code { get; set; } = null!;

    public string? Description { get; set; }

    public virtual ICollection<Role> Roles { get; set; } = new List<Role>();
}
