// Licensed under the MIT license.
using Snap.Hutao.Remastered.Service.Game.Package;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace Snap.Hutao.Remastered.Test;

[TestClass]
public sealed class ConversionSafetyTests
{
    [TestMethod]
    public async Task ManifestReuseRequiresCurrentVersionRegionAndDigest()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            byte[] good = "manifest"u8.ToArray();
            string hash = Convert.ToHexString(MD5.HashData(good));
            int reads = 0;
            Task<byte[]> Fetch(string id, bool overseas = false) => ConversionManifestCache.ReadAsync(root, overseas, id, hash,
                () => { reads++; return Task.FromResult(good); }, static data => data);

            await Fetch("7.3.0/a");
            Check((await Fetch("7.3.0/a")).SequenceEqual(good) && reads == 1);
            await Fetch("7.3.0/a", true);
            await Fetch("7.3.0/b");
            await Fetch("7.4.0/b");
            Check(reads == 4);
            string slot = Path.Combine(root, "Manifests", "chinese.v1");
            byte[] broken = File.ReadAllBytes(slot);
            broken[^1] ^= 1;
            File.WriteAllBytes(slot, broken);
            Check((await Fetch("7.4.0/b")).SequenceEqual(good) && reads == 5);
            File.WriteAllBytes(slot, [0]);
            await Fetch("7.4.0/b");
            Check(reads == 6);
            try
            {
                await ConversionManifestCache.ReadAsync(root, false, "7.5.0", hash, () => Task.FromResult(broken), static data => data);
                throw new InvalidOperationException("Bad online digest accepted");
            }
            catch (InvalidDataException) { }

            await Fetch("7.4.0/b");
            Check(reads == 6);
            ConversionManifestCache.RequireSameVersion("7.3.0.0", "7.3.0", "7.3.0");
            Reject<InvalidDataException>(() => ConversionManifestCache.RequireSameVersion("7.3.0", "7.4.0", "7.4.0"));
            Reject<InvalidDataException>(() => ConversionManifestCache.RequireSameVersion("7.4.0", "7.4.0", "7.3.0"));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void FailureAtEachStepRestoresFilesAndConfig()
    {
        foreach (bool merge in new[] { false, true })
        {
            for (int stop = 0; stop <= 8; stop++)
            {
                string root = Directory.CreateTempSubdirectory().FullName;
                try
                {
                    string game = Path.Combine(root, "game");
                    string cache = Path.Combine(root, "cache");
                    string G(string name) => Path.Combine(game, name);
                    string C(string name) => Path.Combine(cache, name);
                    string from = G("CN_Data");
                    string to = G("OS_Data");
                    Directory.CreateDirectory(G("CN_Data/sub"));
                    Directory.CreateDirectory(cache);
                    foreach (string file in new[] { G("CN.exe"), G("config.ini"), G("CN_Data/sub/file"), G("sdk"),
                        C("CN.exe"), C("OS.exe"), C("config_os.ini"), G("old"), G("old.backup") })
                    {
                        File.WriteAllText(file, Path.GetRelativePath(root, file));
                    }

                    if (merge)
                    {
                        Directory.CreateDirectory(G("OS_Data/sub"));
                        File.WriteAllText(G("OS_Data/sub/file"), "preexisting");
                    }

                    string Snapshot() => string.Join("\n", Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
                        .OrderBy(p => p, StringComparer.Ordinal).Select(p => p + (File.Exists(p) ? Convert.ToHexString(File.ReadAllBytes(p)) : "/")));
                    string before = Snapshot();
                    ConversionTransaction tx = new(game, cache);
                    string stage = tx.NewStage();
                    string Staged(string name)
                    {
                        string path = Path.Combine(stage, name);
                        File.WriteAllText(path, "new");
                        return path;
                    }

                    Action[] steps =
                    [
                        () => tx.Move(G("CN.exe"), C("CN.exe")),
                        () => tx.MoveDirectory(from, to),
                        () => tx.Move(C("OS.exe"), G("OS.exe")),
                        () => tx.Remove(G("sdk")),
                        () => tx.Move(Staged("sdk"), G("bin/new-sdk")),
                        () => tx.Move(G("old"), G("old.backup")),
                        () => tx.Move(Staged("cfg"), G("config.ini")),
                        () => tx.Move(Staged("saved"), C("config_os.ini")),
                    ];
                    foreach (Action action in steps.Take(stop)) { action(); }
                    Reject<FileNotFoundException>(() => tx.Move(G("missing"), G("config.ini")));
                    tx.Rollback(new IOException("test"));
                    Check(before == Snapshot());
                }
                finally { Directory.Delete(root, true); }
            }
        }
    }

    [TestMethod]
    public void LocksAbortAndSuccessfulCommitCleansUp()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string source = Path.Combine(root, "new");
            string dest = Path.Combine(root, "old");
            File.WriteAllText(source, "replacement");
            File.WriteAllText(dest, "original");
            Reject<InvalidDataException>(() => ConversionTransaction.Under(root, "../escape"));
            Reject<InvalidDataException>(() => ConversionTransaction.Under(root, dest));
            if (OperatingSystem.IsWindows())
            {
                ConversionTransaction failed = new(root, root);
                using (File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Reject<IOException>(() => failed.Move(source, dest));
                    failed.Rollback(new IOException());
                }

                Check(File.ReadAllText(dest) == "original");
            }

            ConversionTransaction tx = new(root, root);
            tx.Move(source, dest);
            tx.Commit();
            Check(File.ReadAllText(dest) == "replacement" && Directory.GetFileSystemEntries(root).Length == 1);
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Check(bool valid)
    {
        if (!valid) { throw new InvalidOperationException("Conversion invariant failed"); }
    }
}
