using Microsoft.EntityFrameworkCore;

namespace ECert.Models.ViewModels;

/// <summary>Non-generic shape of a page, so a partial can render any list's pager.</summary>
public interface IPagedResult
{
    int Page { get; }
    int PageSize { get; }
    int TotalCount { get; }
    int TotalPages { get; }
    bool HasPrevious { get; }
    bool HasNext { get; }
    int FirstItemNumber { get; }
    int LastItemNumber { get; }
}

/// <summary>
/// One server-side page of a list plus the totals needed to render navigation. Constructing it
/// normalises the page and page size, so callers can pass raw query-string values safely.
/// </summary>
public sealed class PagedResult<T> : IPagedResult
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    public PagedResult(IReadOnlyList<T> items, int page, int pageSize, int totalCount)
    {
        Items = items;
        PageSize = NormalizePageSize(pageSize);
        TotalCount = Math.Max(totalCount, 0);
        var totalPages = TotalPagesFor(TotalCount, PageSize);
        Page = totalPages == 0 ? 1 : Math.Clamp(NormalizePage(page), 1, totalPages);
    }

    public IReadOnlyList<T> Items { get; }
    public int Page { get; }
    public int PageSize { get; }
    public int TotalCount { get; }
    public int TotalPages => TotalPagesFor(TotalCount, PageSize);
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < TotalPages;
    public int FirstItemNumber => TotalCount == 0 ? 0 : (Page - 1) * PageSize + 1;
    public int LastItemNumber => TotalCount == 0 ? 0 : Math.Min(Page * PageSize, TotalCount);

    public static int NormalizePage(int page) => page < 1 ? 1 : page;

    public static int NormalizePageSize(int pageSize) =>
        pageSize <= 0 ? DefaultPageSize : Math.Min(pageSize, MaxPageSize);

    public static int TotalPagesFor(int totalCount, int pageSize) =>
        pageSize <= 0 || totalCount <= 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
}

public static class PagedResultExtensions
{
    /// <summary>
    /// Counts and slices an already-ordered query in the database. Never materialises the full set
    /// and clamps an out-of-range page to the last page instead of returning an empty view.
    /// </summary>
    public static Task<PagedResult<T>> ToPagedResultAsync<T>(
        this IQueryable<T> query, int page, int pageSize, CancellationToken ct = default) =>
        query.ToPagedResultAsync(query, page, pageSize, ct);

    /// <summary>Same as the single-query overload, but counts over <paramref name="countQuery"/>.</summary>
    public static async Task<PagedResult<T>> ToPagedResultAsync<T>(
        this IQueryable<T> query, IQueryable<T> countQuery, int page, int pageSize, CancellationToken ct = default)
    {
        var size = PagedResult<T>.NormalizePageSize(pageSize);
        var total = await countQuery.CountAsync(ct);
        var totalPages = PagedResult<T>.TotalPagesFor(total, size);
        var current = PagedResult<T>.NormalizePage(page);
        if (totalPages > 0 && current > totalPages) current = totalPages;

        var items = await query
            .Skip((current - 1) * size)
            .Take(size)
            .ToListAsync(ct);

        return new PagedResult<T>(items, current, size, total);
    }
}

/// <summary>Input for <c>_Pagination</c>: the page plus which query-string key drives it.</summary>
public sealed class PaginationViewModel
{
    public PaginationViewModel(IPagedResult result, string pageParam = "page", string ariaLabel = "ترقيم الصفحات")
    {
        Result = result;
        PageParam = string.IsNullOrWhiteSpace(pageParam) ? "page" : pageParam;
        AriaLabel = string.IsNullOrWhiteSpace(ariaLabel) ? "ترقيم الصفحات" : ariaLabel;
    }

    public IPagedResult Result { get; }
    public string PageParam { get; }
    public string AriaLabel { get; }
}
