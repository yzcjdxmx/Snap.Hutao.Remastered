using Snap.Hutao.Plugin.Contracts;
using Snap.Hutao.Plugin.SDK;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Globalization;
using Windows.Media.Ocr;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;

namespace Personal.Pickup;

public static unsafe class Exports
{
    [UnmanagedCallersOnly(EntryPoint = "HutaoPluginCreate", CallConvs = [typeof(CallConvCdecl)])]
    public static int Create(uint abiMajor, nint* result) => PluginExport.Create<PickupPlugin>(abiMajor, result);
}

public sealed class PickupPlugin : HutaoPlugin
{
    private PluginSetting<bool> enabled = null!, preview = null!, gather = null!, drops = null!, chest = null!;
    private PluginSetting<string> deny = null!;
    private PluginSetting<int> interval = null!;
    private static readonly int[] TextHeights = [0, 56, 27, 22, 50, 36];
    private string[] items = [];
    private readonly object gate = new();
    private CancellationTokenSource? current;
    private Task previous = Task.CompletedTask;

    public override void OnLoad(PluginContext context)
    {
        PluginSettings s = context.Settings;
        enabled = s.Register("Scan", false, "开启原神前台拾取提示识别（简中、F 键）。F10 紧急暂停，重新开关识别可恢复");
        preview = s.Register("Preview", true, "仅识别并在胡桃中通知，不按键。确认识别准确后才关闭此项");
        gather = s.Register("Gather", true, "采集食材、矿石和地区特产");
        drops = s.Register("Drops", true, "拾取角色与武器培养素材");
        chest = s.Register("Loot", false, "拾取低星武器、经验书、天赋及武器素材。不会开宝箱");
        deny = s.Register("Exclude", "", "黑名单，多个完整物品名用逗号隔开");
        interval = s.Register("DelayMs", 550, "两次拾取的最小间隔（350～3000 毫秒）");
        items = File.ReadAllLines(Path.Combine(context.PackageDirectory, "items.tsv"));
    }

    public override void OnEnable()
    {
        enabled.Subscribe(Restart); preview.Subscribe(Restart); gather.Subscribe(Restart);
        drops.Subscribe(Restart); chest.Subscribe(Restart); deny.Subscribe(Restart); interval.Subscribe(Restart);
        Restart();
    }

    private void Stop()
    {
        lock (gate)
        {
            current?.Cancel();
            current = null;
        }
    }

    public override void OnDisable() => Stop();

    private void Restart()
    {
        Stop();
        if (!enabled.Value) return;
        var names = Prompt.Allowed(items, gather.Value, drops.Value, chest.Value, deny.Value);
        // A disabled category or excluded item is still a known name; never retry it.
        var known = Prompt.Allowed(items, true, true, true, "");
        foreach (string word in deny.Value.Split(new[] { ',', '，', ';', '；', '、', '|' }))
            if (!string.IsNullOrWhiteSpace(word)) known.Add(Prompt.Clean(word));
        bool dry = preview.Value;
        int wait = Math.Clamp(interval.Value, 350, 3000);
        var dispatcher = Context.CaptureDispatcher();
        var source = new CancellationTokenSource();
        var token = source.Token;
        Task prior = previous;
        lock (gate) current = source;
        previous = Task.Run(async () =>
        {
            async Task Report(string message, NotificationKind kind)
            {
                try
                {
                    if (!token.IsCancellationRequested)
                        await dispatcher.InvokeAsync(() => { if (!token.IsCancellationRequested) Context.Notify(kind, message); });
                }
                catch (Exception) when (token.IsCancellationRequested) { }
            }
            try
            {
                await prior.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                OcrEngine engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"))
                    ?? throw new InvalidOperationException("请安装 Windows 简体中文 OCR 语言组件");
                var stable = new Stability();
                var screen = new Screen();
                var cache = new PromptCache();
                string lastPreview = "";
                long lastUpdate = 0;
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(screen.Delay, token).ConfigureAwait(false);
                    if (Screen.PausePressed())
                    {
                        await Report("拾取识别已暂停。关闭再打开识别可恢复。", NotificationKind.Warning);
                        break;
                    }
                    var frame = screen.Read();
                    if (frame == null)
                    {
                        cache.Clear();
                        stable.Clear();
                        continue;
                    }
                    if (!cache.TryRead(frame, Environment.TickCount64, out string name))
                    {
                        name = "";
                        bool retrySeed = false;
                        foreach (int size in TextHeights)
                        {
                            if (size == 22 && !retrySeed) break;
                            Frame candidate = size == 0 ? frame : frame.AtTextHeight(size);
                            using var image = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(candidate.Pixels),
                                BitmapPixelFormat.Gray8, candidate.Width, candidate.Height);
                            var result = await engine.RecognizeAsync(image);
                            token.ThrowIfCancellationRequested();
                            if (result.Lines.Count > 1) { name = ""; break; }
                            name = result.Lines.Count == 1 ? Prompt.Clean(result.Lines[0].Text) : "";
                            if (Prompt.HasExtraText(name)) { name = ""; break; }
                            name = Prompt.Resolve(name, known, ref retrySeed);
                            if (known.Contains(name)) break;
                        }
                        cache.Remember(frame, name, names.Contains(name), Environment.TickCount64);
                    }
                    long now = Environment.TickCount64;
                    if (!stable.Accept(frame.Window, name, names, now, wait)) continue;
                    if (dry)
                    {
                        if (lastPreview != name || now - lastUpdate > 5000)
                        {
                            await Report("拾取预览 · " + name, NotificationKind.Success);
                            lastPreview = name;
                            lastUpdate = now;
                        }
                        continue;
                    }
                    // Never use an OCR result after switching windows, prompt changes or disable.
                    var fresh = screen.Read();
                    if (fresh == null || !frame.Matches(fresh)) { cache.Clear(); stable.Clear(); continue; }
                    lock (gate)
                    {
                        if (token.IsCancellationRequested) return;
                        Screen.PressIfActive(frame.Window);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                try { await Report("拾取已停用：" + ex.Message, NotificationKind.Error); } catch { }
            }
            finally
            {
                lock (gate) { if (current == source) current = null; }
                source.Dispose();
            }
        });
    }
}
