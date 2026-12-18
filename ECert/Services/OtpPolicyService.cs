using ECert.Data;
using ECert.Models;
using Microsoft.EntityFrameworkCore;

namespace ECert.Services;

/// <summary>
/// Reads (and lazily creates) the single <see cref="OtpPolicy"/> row. The portal OTP service, the
/// verify page and the mobile API all resolve their limits here, so an IT administrator can retune
/// the code policy from <c>/OtpSettings</c> without a redeploy. Every read refreshes
/// <see cref="OtpPolicySnapshot"/> for the call sites that cannot await a query.
/// </summary>
public class OtpPolicyService
{
    private readonly ECertDbContext _db;

    public OtpPolicyService(ECertDbContext db) => _db = db;

    /// <summary>The current policy, creating the default row on first access.</summary>
    public async Task<OtpPolicy> GetAsync(CancellationToken ct = default)
    {
        var policy = await _db.OtpPolicy
            .FirstOrDefaultAsync(p => p.OtpPolicyId == OtpPolicy.SingletonId, ct);

        if (policy is null)
        {
            policy = new OtpPolicy { OtpPolicyId = OtpPolicy.SingletonId };
            _db.OtpPolicy.Add(policy);
            await _db.SaveChangesAsync(ct);
        }

        OtpPolicySnapshot.Update(policy);
        return policy;
    }

    /// <summary>Persists edits and refreshes the runtime snapshot.</summary>
    public async Task SaveAsync(OtpPolicy policy, string actor, CancellationToken ct = default)
    {
        policy.OtpPolicyId = OtpPolicy.SingletonId;
        policy.UpdatedAt = DateTime.Now;
        policy.UpdatedBy = actor;
        _db.OtpPolicy.Update(policy);
        await _db.SaveChangesAsync(ct);
        OtpPolicySnapshot.Update(policy);
    }
}
