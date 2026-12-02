namespace ECert.Models;

/// <summary>
/// The stages an <see cref="Application"/> moves through. The application is the intake record:
/// it exists before a seat is granted and survives a rejection, while the
/// <see cref="Registration"/> (enrollment) is created only when the applicant is admitted.
/// </summary>
public static class ApplicationStages
{
    public const string Draft = "Draft";
    public const string Submitted = "Submitted";
    public const string UnderReview = "UnderReview";
    public const string Waitlisted = "Waitlisted";
    public const string Approved = "Approved";
    public const string Enrolled = "Enrolled";
    public const string Rejected = "Rejected";
    public const string Withdrawn = "Withdrawn";
    public const string Expired = "Expired";
    public const string Cancelled = "Cancelled";

    public static bool IsTerminal(string? stage) => stage is Rejected or Withdrawn or Expired or Cancelled;

    /// <summary>Stages that count towards the batch headcount (a held or confirmed seat).</summary>
    public static bool HoldsSeat(string? stage) => stage is Approved or Enrolled;

    public static string Label(string? stage) => stage switch
    {
        Draft => "مسودة",
        Submitted => "مُقدَّم",
        UnderReview => "قيد المراجعة",
        Waitlisted => "قائمة الانتظار",
        Approved => "مقبول — بانتظار الدفع",
        Enrolled => "مُسجَّل",
        Rejected => "مرفوض",
        Withdrawn => "منسحب",
        Expired => "منتهي",
        Cancelled => "ملغى",
        _ => stage ?? "—"
    };
}

public static class ApplicationSources
{
    public const string Public = "Public";
    public const string Staff = "Staff";
    public const string Import = "Import";

    public static string Label(string? source) => source switch
    {
        Staff => "إدخال إداري",
        Import => "استيراد",
        _ => "الموقع"
    };
}

/// <summary>Lifecycle states of an enrollment (the <see cref="Registration"/> row created on admission).</summary>
public static class EnrollmentStatuses
{
    /// <summary>Admitted and invoiced, but the seat is still reserved until the hold expires.</summary>
    public const string PendingPayment = "PendingPayment";

    /// <summary>Confirmed enrollment: the seat is permanently taken.</summary>
    public const string Accepted = "Accepted";

    public const string Suspended = "Suspended";
    public const string Completed = "Completed";
    public const string Withdrawn = "Withdrawn";
    public const string Cancelled = "Cancelled";
    public const string Rejected = "Rejected";
    public const string Archived = "Archived";

    /// <summary>States that consume a seat in the batch.</summary>
    public static bool OccupiesSeat(string? status) => status is PendingPayment or Accepted or Suspended;

    public static string Label(string? status) => status switch
    {
        PendingPayment => "بانتظار الدفع",
        Accepted => "نشط",
        Suspended => "موقوف",
        Completed => "مكتمل",
        Withdrawn => "منسحب",
        Cancelled => "ملغى — انتهت المهلة",
        Rejected => "مرفوض",
        Archived => "مؤرشف",
        _ => status ?? "—"
    };
}

/// <summary>
/// Catalogue lifecycle only. Registration and dates belong to <see cref="CourseBatch"/>; a course
/// status must never be used as a proxy for "registration is open".
/// </summary>
public static class CourseStatuses
{
    public const string Draft = "Draft";
    public const string Published = "Published";
    public const string OpenForRegistration = "OpenForRegistration";
    public const string InProgress = "InProgress";
    public const string Completed = "Completed";
    public const string Archived = "Archived";

    public static bool IsPubliclyVisible(string? status) =>
        !string.IsNullOrWhiteSpace(status) && status is not (Draft or Archived);

    public static bool CanTransition(string? from, string? to)
    {
        if (from == to) return true;

        return (from, to) switch
        {
            (Draft, Published) => true,
            (Draft, Archived) => true,
            (Published, OpenForRegistration) => true,
            (Published, InProgress) => true,
            (Published, Completed) => true,
            (Published, Archived) => true,
            (OpenForRegistration, Published) => true,
            (OpenForRegistration, InProgress) => true,
            (OpenForRegistration, Completed) => true,
            (OpenForRegistration, Archived) => true,
            (InProgress, Completed) => true,
            (InProgress, Archived) => true,
            (Completed, Archived) => true,
            _ => false
        };
    }

    /// <summary>Statuses reachable from <paramref name="status"/> by a valid transition.</summary>
    public static IReadOnlyList<string> NextStatuses(string? status) => status switch
    {
        Draft => new[] { Published, Archived },
        Published => new[] { OpenForRegistration, InProgress, Completed, Archived },
        OpenForRegistration => new[] { Published, InProgress, Completed, Archived },
        InProgress => new[] { Completed, Archived },
        Completed => new[] { Archived },
        _ => Array.Empty<string>()
    };

    /// <summary>Current status followed by every status it may transition to.</summary>
    public static IReadOnlyList<string> SelectableStatuses(string? status)
    {
        var current = string.IsNullOrWhiteSpace(status) ? Draft : status;
        var next = NextStatuses(current);
        if (next.Count == 0) return new[] { current };

        var result = new List<string>(next.Count + 1) { current };
        result.AddRange(next);
        return result;
    }

    public static string Label(string? status) => status switch
    {
        Draft => "مسودة",
        Published => "منشورة",
        OpenForRegistration => "منشورة — كانت مفتوحة للتسجيل",
        InProgress => "جارية",
        Completed => "منتهية",
        Archived => "مؤرشفة",
        _ => status ?? "—"
    };
}

public static class BatchStatuses
{
    public const string Draft = "Draft";
    public const string Published = "Published";
    public const string Open = "Open";
    public const string InProgress = "InProgress";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";

    /// <summary>The lifecycle is linear: plan, publish, open registration, deliver, close.</summary>
    public static bool CanTransition(string? from, string? to)
    {
        if (from == to) return true;

        return (from, to) switch
        {
            (Draft, Published) => true,
            (Draft, Cancelled) => true,
            (Published, Open) => true,
            (Published, Draft) => true,
            (Published, Cancelled) => true,
            (Open, InProgress) => true,
            (Open, Cancelled) => true,
            (InProgress, Completed) => true,
            (InProgress, Cancelled) => true,
            _ => false
        };
    }

    public static IReadOnlyList<string> NextStatuses(string? status) => status switch
    {
        Draft => new[] { Published, Cancelled },
        Published => new[] { Open, Draft, Cancelled },
        Open => new[] { InProgress, Cancelled },
        InProgress => new[] { Completed, Cancelled },
        _ => Array.Empty<string>()
    };

    public static string Label(string? status) => status switch
    {
        Draft => "مخطَّطة",
        Published => "منشورة",
        Open => "التسجيل مفتوح",
        InProgress => "جارية",
        Completed => "منتهية",
        Cancelled => "ملغاة",
        _ => status ?? "—"
    };
}

public static class DeliveryModes
{
    public const string InPerson = "InPerson";
    public const string Online = "Online";
    public const string Hybrid = "Hybrid";

    public static string Label(string? mode) => mode switch
    {
        Online => "أونلاين",
        Hybrid => "مدمج",
        _ => "حضوري"
    };
}

/// <summary>
/// When an admitted applicant becomes an active enrollment. The hold keeps the seat reserved until
/// the policy is satisfied or the hold expires and the waitlist moves up.
/// </summary>
public static class PaymentPolicies
{
    /// <summary>First recorded payment activates the enrollment (supports installment plans).</summary>
    public const string AnyPayment = "AnyPayment";

    /// <summary>The invoice must be settled in full.</summary>
    public const string FullPayment = "FullPayment";

    public static string Label(string? policy) => policy switch
    {
        FullPayment => "السداد الكامل",
        _ => "أول دفعة"
    };
}

public static class StudentStatuses
{
    public const string Active = "Active";
    public const string Inactive = "Inactive";
    public const string Merged = "Merged";

    public static string Label(string? status) => status switch
    {
        Inactive => "غير نشط",
        Merged => "مدموج",
        _ => "نشط"
    };
}
