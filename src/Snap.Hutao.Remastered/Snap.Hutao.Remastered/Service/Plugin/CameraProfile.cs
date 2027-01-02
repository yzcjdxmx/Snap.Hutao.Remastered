using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Snap.Hutao.Remastered.Service.Plugin;

// The optional LocalCamera package uses ky3 7.3.7.8's Settings section.
// Never merge the launcher's shared file or carry over its other switches.
internal static class CameraProfile
{
    internal const string Id = "LocalCamera";
    internal const string Library = "inject/Ky3-luancher-Plugin.dll";
    internal const string Digest = "78c41e84d74deb4e091e64d4fc03a493e9ac20fd519bbb47bb9db9566dc97dbb";

    internal static (double Min, double Max, double Step)? Range(string name) => name switch
    {
        "freeCamMoveSpeed" => (0.05, 100, 0.05),
        "freeCamSprintMult" => (1, 100, 0.1),
        "freeCamMouseSensitivity" => (0.01, 10, 0.01),
        "freeCamPitchLimit" => (30, 89, 1),
        _ => null,
    };

    internal static string? Create(IReadOnlyDictionary<string, object> values, string version, int craftKey = 0, int craftModifier = 0)
    {
        T Read<T>(string name) => values.TryGetValue(name, out object? value) && value is T typed
            ? typed : throw new InvalidDataException("缺少相机配置 " + name);

        int Key(string name, int min, int max)
        {
            int value = Read<int>(name);
            return value >= min && value <= max ? value : throw new InvalidDataException($"请将 {name} 设为 {min} 到 {max} 之间的整数。");
        }

        string Number(string name)
        {
            var range = Range(name)!.Value;
            if (!decimal.TryParse(Read<string>(name), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
                || value < (decimal)range.Min || value > (decimal)range.Max || value % (decimal)range.Step != 0)
                throw new InvalidDataException($"请检查 {name}，范围 {range.Min} 至 {range.Max}，步长 {range.Step}。");
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        bool enabled = Read<bool>("enableFreeCam");
        bool locked = Read<bool>("enableFreeCamLock");
        int key = Key("freeCamKey", 1, 255);
        int modifier = Key("freeCamModifier", 0, 3);
        int lockKey = Key("freeCamLockKey", 1, 255);
        int lockModifier = Key("freeCamLockModifier", 0, 3);
        string speed = Number("freeCamMoveSpeed");
        string sprint = Number("freeCamSprintMult");
        string sensitivity = Number("freeCamMouseSensitivity");
        string pitch = Number("freeCamPitchLimit");
        if (!enabled) return null;
        if (version != "7.3.0") throw new InvalidDataException("相机插件仅适配原神 7.3.0。");
        if (locked && (key, modifier) == (lockKey, lockModifier))
            throw new InvalidDataException("自由相机与固定镜头的快捷键不能相同。");
        if (craftKey is > 0 and < 255 && ((key, modifier) == (craftKey, craftModifier)
            || (locked && (lockKey, lockModifier) == (craftKey, craftModifier))))
            throw new InvalidDataException("相机快捷键与当前合成台快捷键冲突。");

        return FormattableString.Invariant($"""
            [Settings]
            targetFov=60
            disableVSync=0
            enableFov=0
            disableFog=0
            disableCharFade=0
            hideUID=0
            hideMenuUID=0
            hideQuestBanner=0
            disableDamageText=0
            disableCameraAnim=0
            touchScreen=0
            enablePortableCraft=0
            redirectCraft=0
            craftKey=0
            craftModifier=0
            removeTeamAnim=0
            enableFps=0
            targetFps=60
            redirectDispatch=0
            dispatchKey=0
            dispatchModifier=0
            enableCooking=0
            cookingKey=0
            cookingModifier=0
            enableForge=0
            forgeKey=0
            forgeModifier=0
            enableNoGrass=0
            enableDailyClaim=0
            dailyClaimKey=0
            dailyClaimModifier=0
            enableFreeCam=1
            freeCamKey={key}
            freeCamModifier={modifier}
            enableFreeCamLock={(locked ? 1 : 0)}
            freeCamLockKey={lockKey}
            freeCamLockModifier={lockModifier}
            freeCamMoveSpeed={speed}
            freeCamSprintMult={sprint}
            freeCamMouseSensitivity={sensitivity}
            freeCamPitchLimit={pitch}

            """).ReplaceLineEndings("\r\n");
    }
}
