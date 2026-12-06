using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>Keeps the optional certificate fee of a batch in step with the batch form.</summary>
internal static class BatchFeeSync
{
    public static async Task<string?> SyncCertificateFeeAsync(
        ECertDbContext db, int batchId, decimal amount, string? name, string? description,
        CancellationToken ct = default)
    {
        var existing = await db.CourseFees.Where(f => f.BatchId == batchId).ToListAsync(ct);
        var certificate = existing.FirstOrDefault(f => CourseFeeTypes.IsCertificate(f.FeeType));

        foreach (var other in existing.Where(f => f != certificate).ToList())
            db.CourseFees.Remove(other);

        if (amount < 0)
            return "مبلغ رسوم الشهادة لا يمكن أن يكون سالباً.";

        amount = Math.Round(amount, 2, MidpointRounding.AwayFromZero);
        var displayName = string.IsNullOrWhiteSpace(name) ? "رسوم الشهادة" : name.Trim();
        if (displayName.Length > 150)
            return "اسم الرسم يتجاوز 150 حرفاً.";
        var note = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (note is { Length: > 500 })
            return "وصف رسوم الشهادة يتجاوز 500 حرف.";

        if (amount == 0)
        {
            if (certificate != null)
                db.CourseFees.Remove(certificate);
            return null;
        }

        if (certificate == null)
        {
            certificate = new CourseFee { BatchId = batchId };
            db.CourseFees.Add(certificate);
        }

        certificate.Name = displayName;
        certificate.FeeType = CourseFeeTypes.Certificate;
        certificate.Description = note;
        certificate.Amount = amount;
        certificate.IsOptional = true;
        certificate.IsActive = true;
        certificate.SortOrder = 0;
        return null;
    }
}
