using Snap.Hutao.Plugin.Contracts;
using Snap.Hutao.Plugin.SDK;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Personal.TeamTools;

public static unsafe class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "HutaoPluginCreate", CallConvs = [typeof(CallConvCdecl)])]
    public static int Create(uint abiMajor, nint* result) => PluginExport.Create<TeamToolsPlugin>(abiMajor, result);
}

public sealed class TeamToolsPlugin : HutaoPlugin
{
    private string output = "";
    private string[] lines = [];
    private readonly List<Action> subscribe = [];
    private readonly Dictionary<int, Func<string>> getters = [];

    public override void OnLoad(PluginContext context)
    {
        if (context.PluginId == "LocalCamera")
        {
            // Only register settings here. The host snapshots them for each approved launch.
            PluginSettings settings = context.Settings;
            settings.Register("enableFreeCam", false, "自由相机 · 仅原神 7.3.0。启用后下次启动游戏时加载 ky3 整合模块。");
            settings.Register("freeCamModifier", 2, "自由相机修饰键 · 默认 Alt");
            settings.Register("freeCamKey", 109, "自由相机 VK 码 · 1–255，109 是小键盘减号");
            settings.Register("enableFreeCamLock", false, "固定镜头 · 仅在自由相机开启时生效");
            settings.Register("freeCamLockModifier", 0, "固定镜头修饰键 · 默认无");
            settings.Register("freeCamLockKey", 46, "固定镜头 VK 码 · 1–255，46 是 Delete");
            settings.Register("freeCamMoveSpeed", "15.95", "移动速度 · 0.05–100");
            settings.Register("freeCamSprintMult", "3", "加速倍率 · 1–100");
            settings.Register("freeCamMouseSensitivity", "0.12", "鼠标灵敏度 · 0.01–10");
            settings.Register("freeCamPitchLimit", "89", "俯仰角限制 · 30–89 度");
            return;
        }

        string library = context.PluginId switch
        {
            "LocalTeamCD" => "DisplayCD.dll",
            "LocalMainUI" => "MainUICustomizer.dll",
            "LocalGamepad" => "GamepadCustomPlugin.dll",
            _ => throw new InvalidDataException("未知的配置类型")
        };
        using FileStream stream = File.OpenRead(Path.Combine(context.PackageDirectory, "inject", library));
        string digest = Convert.ToHexStringLower(SHA256.HashData(stream));
        output = Path.Combine(context.DataDirectory, "overlay", digest, "config.ini");
        lines = File.ReadAllLines(Path.Combine(context.PackageDirectory, "defaults.ini"), Encoding.UTF8);
        string section = "", name = "", type = "", tip = "";
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                name = type = tip = "";
                continue;
            }
            int eq = line.IndexOf('=');
            if (section == "General" || eq < 1) continue;
            string value = line[(eq+1)..].Trim();
            switch (line[..eq].Trim())
            {
                case "Name": name = value; break;
                case "Type": type = value; break;
                case "Description": tip = value; break;
                case "Value": Register(context.Settings, index, section, type, value,
                    tip.Length > 0 ? name + " · " + tip : name); break;
            }
        }
        if (getters.Count == 0) throw new InvalidDataException("缺少配置");
    }

    private void Register(PluginSettings settings, int line, string key, string type, string value, string description)
    {
        if (type == "bool")
        {
            var item = settings.Register(key, value == "1", description);
            getters.Add(line, () => item.Value ? "1" : "0");
            subscribe.Add(() => item.Subscribe(Update));
        }
        else if (type == "key")
        {
            var item = settings.Register(key, int.Parse(value, CultureInfo.InvariantCulture), description);
            getters.Add(line, () => item.Value is >= 0 and <= 254 ? item.Value.ToString(CultureInfo.InvariantCulture) : throw new InvalidDataException(key));
            subscribe.Add(() => item.Subscribe(Update));
        }
        else if (type is "string" or "enum" or "float")
        {
            if (key == "MapButton") description += " · 例如 View、Menu、LS、RS、None";
            var item = settings.Register(key, value, description);
            getters.Add(line, () => Normalize(key, item.Value));
            subscribe.Add(() => item.Subscribe(Update));
        }
        else throw new InvalidDataException(key);
    }

    internal static string Normalize(string key, string raw)
    {
        if (raw.Length > 4096 || raw.Any(char.IsControl) || raw.Contains('\u2028') || raw.Contains('\u2029'))
            throw new InvalidDataException(key);
        string value = raw.Trim();
        if (key == "HiddenPaths" && !value.Contains("..") && !value.Contains('*') && value.Split('|').Length <= 128) return value;
        if (key == "MapButton" && value.Length <= 24 && value.All(char.IsAsciiLetterOrDigit)) return value;
        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out double number)
            || !double.IsFinite(number)) throw new InvalidDataException(key);
        bool valid = key switch
        {
            "Scale" => number is >= 0.25 and <= 2.5,
            "GamepadSensitivityMultiplier" => number > 0 && number <= float.MaxValue,
            "MarginLeft" or "MarginRight" or "MarginTop" or "MarginBottom" => Math.Abs(number) <= 4000,
            _ => false
        };
        return valid ? value : throw new InvalidDataException(key);
    }

    public override void OnEnable()
    {
        if (Context.PluginId == "LocalCamera") return;
        try { Save(); }
        catch (InvalidDataException error)
        {
            if (!File.Exists(output))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllLines(output, lines, new UTF8Encoding(false));
            }
            Context.Notify(NotificationKind.Warning, "使用上一次有效配置或默认值，请修正 " + error.Message);
        }
        foreach (var action in subscribe) action();
    }

    private void Update()
    {
        try { Save(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Context.Notify(NotificationKind.Error, "配置未保存，请检查选项或目录权限。 " + ex.Message);
        }
    }

    private void Save()
    {
        string[] copy = (string[])lines.Clone();
        foreach (var item in getters) copy[item.Key] = "Value = " + item.Value();
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        string temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temporary, copy, new UTF8Encoding(false));
            File.Move(temporary, output, true);
        }
        finally { File.Delete(temporary); }
    }
}
