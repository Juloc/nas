using System.Security.Cryptography;

namespace Nas.Backup;

/// <summary>The names of what the app makes on the NAS for a backup (STATE 3b): one user and one shared folder, never a name the caller chooses.</summary>
public static class BackupNames
{
    public const string User = "app-backup", Folder = "app-backup";
}

/// <summary>The row of the one backup target as the app keeps it (migration 004). There is no password here and never one: <see cref="SftpPort"/> 0 means the names are claimed but the target is not finished.</summary>
public sealed record BackupTargetRow(string User, string Folder, int SftpPort, string HostKeyAlgorithm, string HostKeyFingerprint, string MadeFor, DateTimeOffset MadeAt, DateTimeOffset? RenewedAt)
{
    public const string Columns = "user_name, folder, sftp_port, host_key_alg, host_key_fp, made_for, made_at, renewed_at";

    public static BackupTargetRow From(Npgsql.NpgsqlDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetFieldValue<DateTimeOffset>(6), r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7));

    public bool Made => SftpPort > 0;
}

/// <summary>The backup password: 40 characters of upper case, lower case and digits, from the system's random number generator (never our own cryptography), with at least one of each kind so a NAS that asks for a mixed password accepts it.</summary>
public static class BackupPassword
{
    public const int Length = 40;
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ", Lower = "abcdefghijklmnopqrstuvwxyz", Digits = "0123456789", All = Upper + Lower + Digits;

    public static string Make()
    {
        while (true)
        {
            var chars = new char[Length];
            for (var i = 0; i < chars.Length; i++) chars[i] = All[RandomNumberGenerator.GetInt32(All.Length)];          // GetInt32 has no modulo bias
            if (chars.Any(char.IsAsciiLetterUpper) && chars.Any(char.IsAsciiLetterLower) && chars.Any(char.IsAsciiDigit)) return new string(chars);
        }
    }
}
