using Microsoft.EntityFrameworkCore;

namespace Restock.Application.Common;

/// <summary>
/// Paging parameters, bound from <c>?page=1&amp;pageSize=50</c>.
/// </summary>
/// <remarks>
/// Out-of-range values are clamped rather than rejected, so a request is never refused because of
/// its paging. The values are normalized when they are set: everything downstream can use
/// <see cref="Page"/> and <see cref="PageSize"/> as they are. (Normalizing in computed properties
/// instead would expose them as extra query parameters in the OpenAPI document.)
/// </remarks>
public sealed record PageRequest
{
    /// <summary>The largest page size a client can request.</summary>
    public const int MaxPageSize = 200;

    /// <summary>The 1-based page number. Values below 1 are treated as 1.</summary>
    public int Page { get; init => field = Math.Max(1, value); } = 1;

    /// <summary>Items per page, between 1 and <see cref="MaxPageSize"/>. Defaults to 50.</summary>
    public int PageSize { get; init => field = Math.Clamp(value, 1, MaxPageSize); } = 50;
}

/// <summary>
/// The envelope every list endpoint returns, so clients can use one table component for all of them.
/// </summary>
/// <typeparam name="T">The item type.</typeparam>
/// <param name="Items">The items on this page.</param>
/// <param name="Page">The 1-based page number that was returned.</param>
/// <param name="PageSize">The page size that was applied, after clamping.</param>
/// <param name="Total">The total number of items across all pages.</param>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total)
{
    /// <summary>The number of pages, or 0 when there are no items.</summary>
    public int TotalPages => Total == 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);

    /// <summary>An empty result for the given page request.</summary>
    public static PagedResult<T> Empty(PageRequest page) => new([], page.Page, page.PageSize, 0);
}

/// <summary>Paging helpers for EF Core queries.</summary>
public static class PagingExtensions
{
    /// <summary>
    /// Counts the matching rows, then fetches one page of them. Issues two queries.
    /// </summary>
    /// <remarks>The query must already be ordered; otherwise the page contents are not deterministic.</remarks>
    public static async Task<PagedResult<T>> ToPagedAsync<T>(this IQueryable<T> query, PageRequest page, CancellationToken ct)
    {
        var total = await query.CountAsync(ct);
        var items = await query
            .Skip((page.Page - 1) * page.PageSize)
            .Take(page.PageSize)
            .ToListAsync(ct);
        return new PagedResult<T>(items, page.Page, page.PageSize, total);
    }

    /// <summary>Projects the items of a page, keeping its paging metadata.</summary>
    public static PagedResult<TOut> Map<TIn, TOut>(this PagedResult<TIn> page, Func<TIn, TOut> map) =>
        new(page.Items.Select(map).ToList(), page.Page, page.PageSize, page.Total);
}
