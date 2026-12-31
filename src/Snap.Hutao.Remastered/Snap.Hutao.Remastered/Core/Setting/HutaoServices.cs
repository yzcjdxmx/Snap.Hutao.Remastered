// Licensed under the MIT license.
using Snap.Hutao.Remastered.Core.Setting;

namespace Snap.Hutao.Remastered;

// Snapshot once per process, so an in-progress operation cannot change policy midway.
internal static class HutaoServices
{
    internal static bool Paused { get; } = LocalSetting.Get(SettingKeys.PauseHutaoServices, true);
}
