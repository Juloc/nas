namespace Nas;

public sealed record VolumeFact(string Name, long SizeBytes, long UsedBytes, string Status, bool Healthy);

public sealed record DiskFact(string Name, string Model, int? TemperatureC, string Status, bool Healthy);

/// <summary>One open connection on a share: its kind (SMB, NFS and the like), the client's address, and whether it has an open file or a running transfer (null: the NAS did not say).</summary>
public sealed record ConnectionFact(string Type, string Client, bool? Active);

/// <summary>
/// What the adapter read from a NAS in one go (PLAN 3). <see cref="Connections"/> lists the open connections on shares (SMB, AFP, NFS, FTP and the like), never the DSM web sessions, so the app's own login does not keep the NAS awake.
/// <see cref="BusyJobs"/> names work that must not be cut off (a scrub, a rebuild, an update, a backup); a name is a code, never text of the NAS.
/// </summary>
public sealed record NasFacts(string Model, string DsmVersion, long UptimeSeconds, int? TemperatureC, IReadOnlyList<VolumeFact> Volumes, IReadOnlyList<DiskFact> Disks, IReadOnlyList<ConnectionFact> Connections, IReadOnlyList<string> BusyJobs)
{
    public int ShareConnections => Connections.Count;
}
