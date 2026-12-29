// Licensed under the MIT license.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Snap.Hutao.Remastered.Service.Game.Package;

// The launcher supplies a fresh checksum and chunk URLs on every conversion.
// Only the decoded, language-independent "game" manifest goes on disk.
internal static class ConversionManifestCache
{
    private const int MaxBytes = 256 * 1024 * 1024;

    internal static void RequireSameVersion(string installed, string branch, string build)
    {
        if (!Version.TryParse(installed, out Version? local) ||
            !Version.TryParse(branch, out Version? live) ||
            !Version.TryParse(build, out Version? actual) ||
            Normalize(local) != Normalize(live) || Normalize(live) != Normalize(actual))
        {
            throw new InvalidDataException($"转换已停止。游戏版本 {installed}、服务器版本 {branch} 和资源版本 {build} 不一致，请先刷新版本并完成游戏更新。");
        }

        static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
    }

    internal static async Task<T> ReadAsync<T>(string folder, bool overseas, string identity, string checksum,
        Func<Task<byte[]>> download, Func<byte[], T> parse)
    {
        // One slot per region. Never use the file itself as a source of trusted hashes.
        string path = Path.Combine(folder, "Manifests", overseas ? "oversea.v1" : "chinese.v1");
        byte[] key = SHA256.HashData(Encoding.UTF8.GetBytes(identity + "\n" + checksum));
        try
        {
            using FileStream input = File.OpenRead(path);
            if (input.Length > key.Length && input.Length <= MaxBytes + key.Length)
            {
                byte[] header = new byte[key.Length];
                await input.ReadExactlyAsync(header).ConfigureAwait(false);
                if (header.AsSpan().SequenceEqual(key))
                {
                    byte[] payload = new byte[(int)input.Length - key.Length];
                    await input.ReadExactlyAsync(payload).ConfigureAwait(false);
                    if (Valid(payload, checksum))
                    {
                        return parse(payload);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Missing, truncated or inaccessible cache: fetch the authoritative manifest.
        }

        byte[] data = await download().ConfigureAwait(false);
        if (!Valid(data, checksum))
        {
            throw new InvalidDataException(overseas ? "国际服资源清单校验失败" : "国服资源清单校验失败");
        }

        T result = parse(data);
        if (data.Length <= MaxBytes)
        {
            string temp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (FileStream output = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
                {
                    await output.WriteAsync(key).ConfigureAwait(false);
                    await output.WriteAsync(data).ConfigureAwait(false);
                    output.Flush(true);
                }

                File.Move(temp, path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Persistence is optional once the online copy has passed validation.
                try { File.Delete(temp); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
        }

        return result;
    }

    private static bool Valid(byte[] data, string checksum) => data.Length > 0 &&
        string.Equals(Convert.ToHexString(MD5.HashData(data)), checksum, StringComparison.OrdinalIgnoreCase);
}
