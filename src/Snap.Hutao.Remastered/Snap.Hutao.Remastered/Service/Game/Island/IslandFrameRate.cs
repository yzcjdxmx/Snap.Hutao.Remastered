// Copyright (c) Snap Hutao RP. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Remastered.Service.Game.Island;

internal static class IslandFrameRate
{
    // Only the effective switch changes. The saved foreground and background settings
    // remain available when the same preset is used on the mainland client.
    internal static bool ShouldOverride(bool enabled, bool isOversea, bool useNativeOversea)
        => enabled && !(isOversea && useNativeOversea);

    internal static int SelectTarget(
        bool frameRateEnabled,
        int foregroundTargetFps,
        bool backgroundEnabled,
        int backgroundTargetFps,
        int gameProcessId,
        uint foregroundProcessId)
    {
        // A missing foreground window can occur during activation or on another desktop.
        if (frameRateEnabled && backgroundEnabled && backgroundTargetFps is >= 1 and <= 2000
            && gameProcessId > 0 && foregroundProcessId != 0 && foregroundProcessId != (uint)gameProcessId)
        {
            return backgroundTargetFps;
        }

        return foregroundTargetFps;
    }
}
