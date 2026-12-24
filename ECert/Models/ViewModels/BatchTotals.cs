namespace ECert.Models.ViewModels;

/// <summary>Money figures of one batch. <see cref="Savings"/> is derived, never stored.</summary>
public sealed record BatchTotals(decimal Collected, decimal Refunded, decimal Expenses, decimal Outstanding,
    decimal PendingExpenses)
{
    public decimal Savings => Collected - Refunded - Expenses;
}
