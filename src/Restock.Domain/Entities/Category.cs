using System;
using System.Collections.Generic;

namespace Restock.Domain.Entities;

public partial class Category
{
    public Guid Id { get; set; }

    public Guid? ParentId { get; set; }

    public string Name { get; set; } = null!;

    public string NameEn { get; set; } = null!;

    public string Slug { get; set; } = null!;

    public string Path { get; set; } = null!;

    public short SortOrder { get; set; }

    public string? IconUrl { get; set; }

    public bool IsActive { get; set; } = true;

    public virtual ICollection<Category> Children { get; set; } = new List<Category>();

    public virtual Category? Parent { get; set; }

    public virtual ICollection<Product> Products { get; set; } = new List<Product>();
}
