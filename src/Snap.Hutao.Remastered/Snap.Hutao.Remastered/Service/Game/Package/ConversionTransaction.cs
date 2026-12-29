// Licensed under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Snap.Hutao.Remastered.Service.Game.Package;

// One transaction for both manual conversion and conversion during launch.
// Undo in reverse order, including moves between the two server caches.
internal sealed class ConversionTransaction
{
    private readonly Stack<Action> undo = new();
    private readonly string game;
    private readonly string cache;
    private readonly string id = $".hutao-convert-{Guid.NewGuid():N}";

    internal ConversionTransaction(string gameDirectory, string cacheDirectory)
    {
        game = Path.GetFullPath(gameDirectory);
        cache = Path.GetFullPath(cacheDirectory);
    }

    internal string NewStage()
    {
        string path = Path.Combine(game, id, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    internal static string Under(string root, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string path = Path.GetFullPath(name, Path.GetFullPath(root));
        string relative = Path.GetRelativePath(root, path);
        if (relative is "." or ".." || relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            Path.IsPathRooted(name) || Path.IsPathRooted(relative) || name.Contains(':'))
        {
            throw new InvalidDataException($"无效的资源路径 {name}");
        }

        return path;
    }

    private void EnsureParent(string path)
    {
        string parent = Path.GetDirectoryName(path) ?? throw new DirectoryNotFoundException(path);
        if (!Directory.Exists(parent))
        {
            EnsureParent(parent);
            Directory.CreateDirectory(parent);
            undo.Push(() => Directory.Delete(parent, false));
        }
    }

    private static bool HasFile(string path)
    {
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                throw new IOException($"无法安全替换 {path}");
            }

            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal void Remove(string path)
    {
        if (!HasFile(path))
        {
            return;
        }

        string root = Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(cache) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase) ? cache : game;
        string saved = Path.Combine(root, id, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
        File.Move(path, saved);
        undo.Push(() => File.Move(saved, path));
    }

    internal void Move(string source, string target, bool optional = false)
    {
        if (!HasFile(source))
        {
            if (optional)
            {
                return;
            }

            throw new FileNotFoundException("缺少待转换文件", source);
        }

        EnsureParent(target);
        Remove(target);
        File.Move(source, target);
        undo.Push(() => File.Move(target, source));
    }

    // Prefer a single rename. If both folders exist, merge only overlapping subtrees.
    internal void MoveDirectory(string source, string target)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0 ||
            (Directory.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0))
        {
            throw new IOException($"无法安全合并链接目录 {source}");
        }

        if (!Directory.Exists(target))
        {
            Directory.Move(source, target);
            undo.Push(() => Directory.Move(target, source));
            return;
        }

        foreach (string item in Directory.GetFileSystemEntries(source))
        {
            string dest = Path.Combine(target, Path.GetFileName(item));
            if (Directory.Exists(item))
            {
                MoveDirectory(item, dest);
            }
            else
            {
                Move(item, dest);
            }
        }

        Directory.Delete(source, false);
        undo.Push(() => Directory.CreateDirectory(source));
    }

    internal void Commit()
    {
        undo.Clear();
        Cleanup();
    }

    internal void Rollback(Exception cause)
    {
        List<Exception> failures = new();
        while (undo.TryPop(out Action? reverse))
        {
            try { reverse(); }
            catch (Exception error) { failures.Add(error); }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException($"转换失败，部分文件未能恢复。请保留游戏目录和服务器缓存下的 {id}，不要再次转换。", failures.Prepend(cause));
        }

        Cleanup();
    }

    private void Cleanup()
    {
        foreach (string root in new[] { game, cache })
        {
            string path = Path.Combine(root, id);
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Never roll back committed files due to temporary file cleanup.
            }
        }
    }
}
