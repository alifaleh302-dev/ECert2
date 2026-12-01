using System.ComponentModel.DataAnnotations;

namespace ECert.Models;

/// <summary>
/// A snapshot of a course fee as the applicant chose it. Copied to the enrollment's
/// <see cref="RegistrationFee"/> rows on admission, so editing a course fee later never reprices a
/// submitted application.
/// </summary>
public class ApplicationFee
{
    [Key]
    public int ApplicationFeeId { get; set; }

    [Required]
    public int ApplicationId { get; set; }
    public Application? Application { get; set; }

    public int? CourseFeeId { get; set; }
    public CourseFee? CourseFee { get; set; }

    [Required]
    [StringLength(150)]
    public string Name { get; set; } = string.Empty;

    [Required]
    [StringLength(30)]
    public string FeeType { get; set; } = CourseFeeTypes.Certificate;

    [StringLength(500)]
    public string? Description { get; set; }

    public decimal Amount { get; set; }

    public bool IsOptional { get; set; }

    public bool IsSelected { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
