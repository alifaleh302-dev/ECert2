using System.Security.Claims;

namespace ECert.Services;

/// <summary>
/// The finance area has four fixed tabs: today's work, batches, approvals and records. Every other
/// finance page is reached from the records tab. Visibility is still decided only by
/// <see cref="AdminPrincipalExtensions.CanAccessSection"/>.
/// </summary>
public static class FinanceNavigation
{
    public const string RecordsController = "MoneyRecords";

    public sealed record Page(string Controller, string Label, string Icon, string Hint = "");

    public static readonly IReadOnlyList<Page> Tabs = new Page[]
    {
        new("Money", "اليوم", "bi-lightning-charge"),
        new("BatchFinance", "الدفعات", "bi-calendar3-range"),
        new("Approvals", "الاعتمادات", "bi-check2-square"),
        new(RecordsController, "السجلات", "bi-folder2-open"),
    };

    public static readonly IReadOnlyList<(string Title, Page[] Pages)> Records = new (string, Page[])[]
    {
        ("القبض", new Page[]
        {
            new("Payments", "سندات القبض", "bi-cash-stack", "كل ما استُلم"),
            new("Invoices", "الفواتير", "bi-receipt", "المطلوب والمدفوع"),
            new("Installments", "الأقساط والخطط", "bi-calendar-check", "مواعيد السداد"),
            new("Receivables", "المتأخرات", "bi-exclamation-diamond", "من لم يسدد"),
            new("Refunds", "استرداد الرسوم", "bi-arrow-counterclockwise", "المبالغ المعادة"),
            new("Exemptions", "الإعفاءات", "bi-percent", "الخصومات المعتمدة"),
        }),
        ("الصندوق والمصروفات", new Page[]
        {
            new("Custody", "العهدة والتوريد", "bi-wallet2", "ما بيد الموظفين"),
            new("Cashbox", "الصندوق", "bi-safe", "الرصيد والحركة"),
            new("Expenses", "المصروفات", "bi-cart-dash", "العامة وللدفعات"),
            new("ExpenseCategories", "بنود المصروفات", "bi-tags", "الأنواع وحدودها"),
        }),
        ("التقارير", new Page[]
        {
            new("Finance", "المؤشرات", "bi-speedometer2", "صورة عامة"),
            new("Reports", "تقارير الإيرادات", "bi-graph-up-arrow", "حسب الفترة"),
            new("FinancialAudit", "سجل التدقيق", "bi-shield-check", "من فعل ماذا"),
        }),
    };

    /// <summary>The tab a finance page belongs to, or null for a page outside the finance area.</summary>
    public static string? TabOf(string controller)
    {
        bool Is(Page page) => string.Equals(page.Controller, controller, StringComparison.OrdinalIgnoreCase);
        return Tabs.FirstOrDefault(Is)?.Controller
            ?? (Records.Any(group => group.Pages.Any(Is)) ? RecordsController : null);
    }

    public static IReadOnlyList<Page> VisibleTabs(ClaimsPrincipal user) =>
        Tabs.Where(page => user.CanAccessSection(page.Controller)).ToList();
}
