using Base.Accounts;
using Base.Data;
using Nas.Wake;

namespace Nas;

/// <summary>
/// C-32: what keeps the NAS awake in a person's name ends with their access: their leases through the AI's tool door, and those of the connected apps whose key this same ending took back (that key can neither renew nor release them any more).
/// </summary>
public sealed class LeasesEnding(TimeProvider clock) : IAccessEnding
{
    public async Task EndAsync(SqlTx tx, Guid person, CancellationToken ct) =>
        await tx.ExecAsync(
            "update leases set ended_at = $2, end_reason = 'released' where ended_at is null and (" +
            "(owner_id is null and app = $3 and person = (select left(name, $4) from users where id = $1)) or " +
            "owner_id in (select id from connected_apps where granted_by = $1 and revoked_at = now()))",
            ct, person, clock.GetUtcNow(), AiApp.Key, LeaseInput.MaxPerson);
}
