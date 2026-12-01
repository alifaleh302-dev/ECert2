namespace ECert.Models.ViewModels;

/// <summary>The optional filters the batch reports list honours.</summary>
public sealed record BatchReportFilter(int? CourseId, string? Status, string? Search);

/// <summary>One row of the batch reports list: the batch, its course, and its live seat counters.</summary>
public sealed class BatchReportRowViewModel
{
    public int BatchId { get; init; }
    public int CourseId { get; init; }
    public string CourseName { get; init; } = "—";
    public string BatchCode { get; init; } = string.Empty;
    public string? BatchName { get; init; }
    public string Status { get; init; } = string.Empty;
    public DateTime? StartDate { get; init; }
    public int Capacity { get; init; }
    public int Occupied { get; init; }
    public int Waitlisted { get; init; }
    public int ApplicationsCount { get; init; }

    /// <summary>Seats left; null when the batch has no cap (capacity 0 means unlimited).</summary>
    public int? Available => Capacity > 0 ? Math.Max(0, Capacity - Occupied) : null;

    public bool IsFull => Capacity > 0 && Occupied >= Capacity;

    public string StatusLabel => BatchStatuses.Label(Status);
}

/// <summary>One slice of the applications funnel, labelled with the Arabic stage name.</summary>
public sealed class BatchStageCountViewModel
{
    public string Stage { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public int Count { get; init; }
}

/// <summary>One slice of the enrollment-status distribution inside a batch.</summary>
public sealed class BatchRegistrationStatusCountViewModel
{
    public string Status { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public int Count { get; init; }
}

/// <summary>
/// The batch's invoice totals. Cancelled invoices are counted but excluded from the money totals;
/// paid amounts come from <see cref="Invoice.PaidAmount"/>, which is already net of approved refunds,
/// so the payments and refunds are never added on top of each other.
/// </summary>
public sealed class BatchFinanceViewModel
{
    public int InvoiceCount { get; init; }
    public decimal TotalInvoiced { get; init; }
    public decimal Paid { get; init; }
    public decimal Remaining { get; init; }
    public int CancelledInvoiceCount { get; init; }
    public int PaidInvoiceCount { get; init; }
}

/// <summary>A read-only roster row: the enrollment and its invoice state.</summary>
public sealed class BatchStudentRowViewModel
{
    public int RegistrationId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Phone { get; init; } = string.Empty;
    public string RegistrationStatus { get; init; } = string.Empty;
    public string RegistrationStatusLabel { get; init; } = string.Empty;
    public string? InvoiceNumber { get; init; }
    public string? InvoiceStatus { get; init; }
    public string InvoiceStatusLabel { get; init; } = "—";
    public decimal Paid { get; init; }
    public decimal Remaining { get; init; }
}

/// <summary>Everything the batch report detail page and its CSV export need.</summary>
public sealed class BatchReportDetailViewModel
{
    public int BatchId { get; init; }
    public int CourseId { get; init; }
    public string CourseName { get; init; } = "—";
    public string BatchCode { get; init; } = string.Empty;
    public string? BatchName { get; init; }
    public string Status { get; init; } = string.Empty;
    public DateTime? StartDate { get; init; }
    public DateTime? EndDate { get; init; }

    public int Capacity { get; init; }
    public int Occupied { get; init; }
    public int Waitlisted { get; init; }
    public decimal OccupancyPercent { get; init; }

    /// <summary>Seats left; null when the batch has no cap.</summary>
    public int? Available => Capacity > 0 ? Math.Max(0, Capacity - Occupied) : null;

    public List<BatchStageCountViewModel> Stages { get; init; } = new();
    public List<BatchRegistrationStatusCountViewModel> RegistrationStatuses { get; init; } = new();
    public BatchFinanceViewModel Finance { get; init; } = new();
    public List<BatchStudentRowViewModel> Students { get; init; } = new();
}
