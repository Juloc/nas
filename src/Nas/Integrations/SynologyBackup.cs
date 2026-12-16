using System.Globalization;
using System.Text.Json;
using Base.Core;

namespace Nas;

// The backup target through the DSM Web API (STATE 3b). Every API name, version and field here is marked "zu pruefen on DSM 6.2.4": from the documentation and memory, not seen on the real NAS yet.
// The password goes only in the body of a POST (users create and set), never into an address, a log or an error; every failure is an error with a code of ours.
public sealed partial class SynologyDsm62Adapter
{
    // zu pruefen on DSM 6.2.4: the names and the highest version of each call
    private static readonly (string Api, int Version) Users = ("SYNO.Core.User", 1);
    private static readonly (string Api, int Version) Shares = ("SYNO.Core.Share", 1);
    private static readonly (string Api, int Version) SharePermission = ("SYNO.Core.Share.Permission", 1);
    private static readonly (string Api, int Version) Sftp = ("SYNO.Core.FileServ.FTP.SFTP", 1);

    public Task<Result<int>> EnsureBackupTargetAsync(BackupTargetRequest r, Func<CancellationToken, Task> claim, CancellationToken ct) =>
        InSession<int>(ct, async (apis, sid) =>
        {
            // the shares: their names (to refuse a folder that is the owner's, and to deny the rest) and the volume of the first configured one (where the folder goes)
            // zu pruefen on DSM 6.2.4: SYNO.Core.Share list, with the field vol_path as an additional
            var shares = await Call(apis, Shares, "list", sid, [("shareType", "all"), ("additional", "[\"vol_path\"]")], ct);
            if (!shares.Ok) return At(shares.Error!, "share.list");
            var found = new List<(string Name, string Volume)>();
            try { foreach (var s in Array(shares.Value, "shares")) found.Add((Text(s, "name"), Text(s, "vol_path"))); }
            catch (Exception e) when (e is FormatException or InvalidOperationException) { return Unknown("share.list", shares.Value); }
            var volume = found.FirstOrDefault(s => string.Equals(s.Name, r.FirstShare, StringComparison.OrdinalIgnoreCase)).Volume;
            if (string.IsNullOrEmpty(volume)) return NasErrors.Of(NasErrors.BackupNoVolume, "The first configured share is not on the NAS, so there is no volume for the backup folder.");

            // zu pruefen on DSM 6.2.4: SYNO.Core.User list of the local users
            var users = await Call(apis, Users, "list", sid, [("type", "local"), ("offset", "0"), ("limit", "-1")], ct);
            if (!users.Ok) return At(users.Error!, "user.list");
            var userExists = false;
            try { foreach (var u in Array(users.Value, "users")) userExists |= string.Equals(Text(u, "name"), r.User, StringComparison.OrdinalIgnoreCase); }
            catch (Exception e) when (e is FormatException or InvalidOperationException) { return Unknown("user.list", users.Value); }
            var folderExists = found.Any(s => string.Equals(s.Name, r.Folder, StringComparison.OrdinalIgnoreCase));

            // a thing the owner made is never taken over: it is refused before anything changes
            if ((userExists || folderExists) && !r.Known)
                return Error.Conflict(NasErrors.BackupNameTaken, "The NAS already has a user or a folder with the backup name that this app did not make.");
            await claim(ct);

            // the user: a new password for the one we made, or a new user (zu pruefen on DSM 6.2.4: create and set take name and password in the body)
            var form = userExists
                ? new[] { ("name", r.User), ("password", r.Password.Reveal()) }
                : [("name", r.User), ("password", r.Password.Reveal()), ("description", "Backup target of the NAS app"), ("cannot_chg_passwd", "true"), ("passwd_never_expire", "true"), ("expired", "normal")];
            var user = await Call(apis, Users, userExists ? "set" : "create", sid, form, ct);
            if (!user.Ok) return At(user.Error!, userExists ? "user.set" : "user.create");

            if (!folderExists)
            {
                // zu pruefen on DSM 6.2.4: SYNO.Core.Share create takes the name and a "shareinfo" JSON; strings in these forms are JSON-quoted
                var info = JsonSerializer.Serialize(new Dictionary<string, object> { ["name"] = r.Folder, ["vol_path"] = volume, ["desc"] = "Backup target of the NAS app", ["hidden"] = false, ["enable_recycle_bin"] = false });
                var made = await Call(apis, Shares, "create", sid, [("name", Quote(r.Folder)), ("shareinfo", info)], ct);
                if (!made.Ok) return At(made.Error!, "share.create");
            }

            // read-write on the folder, an explicit deny on every other share (zu pruefen on DSM 6.2.4: SYNO.Core.Share.Permission set)
            var grant = await SetPermission(apis, sid, r.Folder, r.User, deny: false, ct);
            if (!grant.Ok) return At(grant.Error!, "permission.grant");
            foreach (var other in found.Select(s => s.Name).Where(n => !string.Equals(n, r.Folder, StringComparison.OrdinalIgnoreCase)))
            {
                var denied = await SetPermission(apis, sid, other, r.User, deny: true, ct);
                if (!denied.Ok) return At(denied.Error!, "permission.deny");
            }

            // SFTP on, keeping its port (zu pruefen on DSM 6.2.4: get answers enable and sftp_port, set takes the same)
            var sftp = await Call(apis, Sftp, "get", sid, [], ct);
            if (!sftp.Ok) return At(sftp.Error!, "sftp.get");
            // zu pruefen on DSM 6.2.4: the name of the port field; the first of these names that the answer has is the one "set" takes back
            var portField = new[] { "sftp_port", "portnum", "sftp_portnum", "port" }.FirstOrDefault(n => sftp.Value.ValueKind == JsonValueKind.Object && sftp.Value.TryGetProperty(n, out _));
            int port;
            try { port = portField is not null && Number(sftp.Value, portField) is { } p ? checked((int)p) : throw new FormatException("sftp port"); }
            catch (Exception e) when (e is FormatException or OverflowException or InvalidOperationException) { return Unknown("sftp.get", sftp.Value); }
            if (port is < 1 or > 65535) return Unknown("sftp.get", sftp.Value);
            var on = sftp.Value.TryGetProperty("enable", out var enable) && enable.ValueKind == JsonValueKind.True;
            if (!on)
            {
                var set = await Call(apis, Sftp, "set", sid, [("enable", "true"), (portField!, port.ToString(CultureInfo.InvariantCulture))], ct);
                if (!set.Ok) return At(set.Error!, "sftp.set");
            }
            return port;
        });

    private async Task<Result<JsonElement>> SetPermission(Dictionary<string, Api> apis, string sid, string share, string user, bool deny, CancellationToken ct)
    {
        var permissions = JsonSerializer.Serialize(new[] { new Dictionary<string, object> { ["name"] = user, ["is_readonly"] = false, ["is_writable"] = !deny, ["is_deny"] = deny } });
        return await Call(apis, SharePermission, "set", sid, [("name", Quote(share)), ("user_group_type", "local_user"), ("permissions", permissions)], ct);
    }

    private static string Quote(string s) => JsonSerializer.Serialize(s);

    /// <summary>
    /// A refusal or an answer this app did not understand, with the step it came from in <see cref="Error.Fields"/> ("step"): the history and the caller then say which call of the NAS it was. Only names of calls, DSM's
    /// number and the field names of an answer go there, never a value of it.
    /// </summary>
    internal static Error At(Error e, string step)
    {
        var fields = new Dictionary<string, string>(e.Fields ?? new Dictionary<string, string>()) { ["step"] = step };
        return e with { Fields = fields };
    }

    private static Error Unknown(string step, JsonElement answer)
    {
        var keys = answer.ValueKind == JsonValueKind.Object ? string.Join(",", answer.EnumerateObject().Select(p => p.Name).Where(n => n.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')).Take(12)) : answer.ValueKind.ToString();
        return At(NasErrors.Of(NasErrors.UnknownAnswer, "The NAS answered in a form this app does not understand.") with { Fields = new Dictionary<string, string> { ["keys"] = keys } }, step);
    }
}
