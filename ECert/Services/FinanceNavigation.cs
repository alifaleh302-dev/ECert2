using System.Security.Claims;

namespace ECert.Services;

/// <summary>
/// The five finance hubs shown in the sidebar, each grouping related pages as tabs. Visibility of a
/// page is still decided only by <see cref="AdminPrincipalExtensions.CanAccessSection"/>.
/// </summary>
public static class FinanceNavigation
{
    public sealed record Page(string Controller, string Label, string Icon);
    public sealed record Hub(string Label, string Icon, IReadOnlyList<Page> Pages);

    public static readonly IReadOnlyList<Hub> Hubs = new Hub[]
    {
        new("نظرة عامة", "bi-speedometer2", new Page[]
        {
            new("Finance", "لوحة المؤشرات", "bi-speedometer2"),
            new("Reports", "تقارير الإيرادات", "bi-graph-up-arrow"),
        }),
        new("مالية الدفعات", "bi-calendar3-range", new Page[]
        {
            new("BatchFinance", "مالية الدفعات", "bi-calendar3-range"),
        }),
        new("التحصيل والعهدة", "bi-cash-stack", new Page[]
        {
            new("Payments", "سندات القبض", "bi-cash-stack"),
            new("Invoices", "الفواتير", "bi-receipt"),
            new("Installments", "الأقساط والخطط", "bi-calendar-check"),
            new("Receivables", "المتأخرات", "bi-exclamation-diamond"),
            new("Custody", "عهدة الموظف والتوريد", "bi-wallet2"),
            new("Refunds", "استرداد الرسوم", "bi-arrow-counterclockwise"),
            new("Exemptions", "الإعفاءات المالية", "bi-percent"),
        }),
        new("الاعتمادات", "bi-check2-square", new Page[]
        {
            new("Approvals", "بانتظار الاعتماد", "bi-check2-square"),
        }),
        new("السجلات والإعدادات", "bi-journal-text", new Page[]
        {
            new("Cashbox", "الصندوق", "bi-safe"),
            new("Expenses", "المصروفات", "bi-cart-dash"),
            new("ExpenseCategories", "بنود المصروفات", "bi-tags"),
            new("FinancialAudit", "سجل التدقيق المالي", "bi-shield-check"),
        }),
    };

    public static Hub? HubOf(string controller) => Hubs.FirstOrDefault(hub =>
        hub.Pages.Any(page => string.Equals(page.Controller, controller, StringComparison.OrdinalIgnoreCase)));

    public static IReadOnlyList<Page> VisiblePages(ClaimsPrincipal user, Hub hub) =>
        hub.Pages.Where(page => user.CanAccessSection(page.Controller)).ToList();
}
