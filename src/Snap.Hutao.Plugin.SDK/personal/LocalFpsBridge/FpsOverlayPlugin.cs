using Snap.Hutao.Plugin.Contracts;
using Snap.Hutao.Plugin.SDK;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LocalFpsBridge;

public static unsafe class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "HutaoPluginCreate", CallConvs = [typeof(CallConvCdecl)])]
    public static int Create(uint abiMajor, nint* result) => PluginExport.Create<FpsOverlayPlugin>(abiMajor, result);
}

public sealed class FpsOverlayPlugin : HutaoPlugin
{
    private readonly Dictionary<string, PluginSetting<bool>> switches = new();
    private PluginSetting<string> overlayText = null!;
    private PluginSetting<int> overlayX = null!;
    private PluginSetting<int> overlayY = null!;
    private PluginSetting<int> hotkey = null!;
    private string template = string.Empty;
    private string configuration = string.Empty;

    public override void OnLoad(PluginContext context)
    {
        PluginSettings settings = context.Settings;
        switches.Add("ShowFPS", settings.Register("ShowFPS", true, "显示帧率"));
        switches.Add("ShowCPU", settings.Register("ShowCPU", true, "显示 CPU 占用"));
        switches.Add("ShowGPU", settings.Register("ShowGPU", true, "显示显卡延迟"));
        switches.Add("ShowTime", settings.Register("ShowTime", true, "显示当前时间"));
        switches.Add("ShowCustomText", settings.Register("ShowCustomText", true, "显示自定义文字"));
        overlayText = settings.Register("CustomOverlayText", "Ciallo～(∠・ω< )⌒★", "单行文字，最多 200 字节");
        overlayX = settings.Register("OverlayX", 20, "水平坐标，0 到 16384");
        overlayY = settings.Register("OverlayY", 20, "垂直坐标，0 到 16384");
        hotkey = settings.Register("ToggleKey", 118, "重载热键，112 到 123 对应 F1 到 F12");
    }

    public override void OnEnable()
    {
        string directory = Path.Combine(Context.PackageDirectory, "inject");
        template = File.ReadAllText(Path.Combine(directory, "config.template.ini"));
        using FileStream library = File.OpenRead(Path.Combine(directory, "FPS.dll"));
        string digest = Convert.ToHexStringLower(SHA256.HashData(library));
        string runtime = Path.Combine(Context.DataDirectory, "overlay", digest);
        Directory.CreateDirectory(runtime);
        configuration = Path.Combine(runtime, "config.ini");
        WriteConfiguration();
        foreach (PluginSetting<bool> setting in switches.Values) { setting.Subscribe(UpdateConfiguration); }
        overlayText.Subscribe(UpdateConfiguration);
        overlayX.Subscribe(UpdateConfiguration);
        overlayY.Subscribe(UpdateConfiguration);
        hotkey.Subscribe(UpdateConfiguration);
    }

    private void UpdateConfiguration()
    {
        try { WriteConfiguration(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Context.Notify(NotificationKind.Error, "FPS 叠加设置未写入：" + ex.Message);
        }
    }

    private void WriteConfiguration()
    {
        string text = overlayText.Value;
        if (text.Any(character => char.IsControl(character) || char.IsSurrogate(character)) || Encoding.UTF8.GetByteCount(text) > 200)
        {
            throw new InvalidDataException("自定义文字须为单行、无控制字符且不超过 200 字节。");
        }

        Dictionary<string, string> values = switches.ToDictionary(item => item.Key, item => item.Value.Value ? "1" : "0");
        values.Add("CustomOverlayText", text);
        values.Add("OverlayX", Math.Clamp(overlayX.Value, 0, 16384).ToString(CultureInfo.InvariantCulture) + ".0");
        values.Add("OverlayY", Math.Clamp(overlayY.Value, 0, 16384).ToString(CultureInfo.InvariantCulture) + ".0");
        values.Add("ToggleKey", Math.Clamp(hotkey.Value, 112, 123).ToString(CultureInfo.InvariantCulture));

        string section = string.Empty;
        string[] lines = template.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            int separator = line.IndexOf('=');
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
            }
            else if (separator >= 0 &&
                line[..separator].Trim().Equals("Value", StringComparison.OrdinalIgnoreCase) && values.Remove(section, out string? value))
            {
                lines[i] = "Value = " + value;
            }
        }

        if (values.Count != 0)
        {
            throw new InvalidDataException("原 FPS 配置模板缺少字段：" + string.Join(", ", values.Keys));
        }

        string temporary = configuration + ".tmp";
        try
        {
            File.WriteAllText(temporary, string.Join("\r\n", lines), new UTF8Encoding(false));
            File.Move(temporary, configuration, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
