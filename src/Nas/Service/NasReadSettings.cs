using Base.Service;

namespace Nas;

/// <summary>
/// The tool <c>nas_read_settings</c>: the same read as the settings forms (<see cref="ReadNasSettings"/>). Its answer is a <see cref="NasConfig"/>, which holds no password, only whether there is one (<c>HasPassword</c>).
/// </summary>
[Tool]
public sealed class NasReadSettings : ReadNasSettings
{
}
