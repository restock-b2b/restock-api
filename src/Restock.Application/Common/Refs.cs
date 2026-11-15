namespace Restock.Application.Common;

/// <summary>A company as it appears inside another resource (an order, a partnership).</summary>
public sealed record CompanyRef(Guid Id, string Name);
