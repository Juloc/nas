using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

/// <summary>
/// The NAS settings for the two settings forms. The answer is a <see cref="NasConfig"/>, which has no password in it (only "there is one"), so no page can show it. There is one NAS row, shared by the installation; an administrator only (the permission of the installation settings).
/// </summary>
[NoTool("the settings of the NAS account are for the person at the forms, never for an AI")]
public sealed class ReadNasSettings : Service<None, NasConfig>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<NasConfig>> Run(Call<None> c) =>
        (await c.Sql.QueryAsync($"select {NasConfig.Columns} from nas where id = 1", NasConfig.From, c.Ct))[0];
}
