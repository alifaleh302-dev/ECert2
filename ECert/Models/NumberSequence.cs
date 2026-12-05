namespace ECert.Models;

/// <summary>
/// A monotonic counter per document family and calendar year. Numbers are handed out inside a
/// transaction that locks the row, so two concurrent requests can never receive the same value.
/// </summary>
public class NumberSequence
{
    /// <summary>Document family, e.g. <c>Application</c>, <c>Registration</c> or <c>Student</c>.</summary>
    public string Name { get; set; } = string.Empty;

    public int Year { get; set; }

    /// <summary>The last value handed out for this family/year; incremented in place on allocation.</summary>
    public long NextValue { get; set; }
}
