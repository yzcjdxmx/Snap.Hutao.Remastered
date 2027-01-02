using Snap.Hutao.Plugin.Packaging;
using System.IO;
using System.Security.Cryptography;

namespace Snap.Hutao.Remastered.Service.Plugin;

// Immutable per-launch contribution, produced only from an approved, active package.
// This is an internal host record, not an ABI or arbitrary target-process service.
internal sealed record PluginGameLibrary(string PluginName, string RelativePath, string FullPath, string Sha256, string? ConfigurationDirectory = null, string? CameraIni = null)
{
    internal PluginGameLibrary PrepareForLaunch()
    {
        using FileStream source = OpenVerified();
        if (ConfigurationDirectory is null)
        {
            return this;
        }

        // These plugins read their own INI beside the DLL. Keep mutable settings
        // outside the verified package workspace, and verify the staged DLL again.
        PackagePaths.RejectReparseAncestors(ConfigurationDirectory);
        string config = Path.Combine(ConfigurationDirectory, CameraIni is null ? "config.ini" : "dll_config.ini");
        PackagePaths.RejectReparseAncestors(config);
        if (CameraIni is not null)
        {
            if (RelativePath != CameraProfile.Library || Sha256 != CameraProfile.Digest)
                throw new InvalidDataException("相机模块不匹配。");
            Directory.CreateDirectory(ConfigurationDirectory);
            string scratch = Path.Combine(ConfigurationDirectory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (StreamWriter writer = new(new FileStream(scratch, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                {
                    writer.Write(CameraIni);
                }
                File.Move(scratch, config, overwrite: true);
            }
            finally { File.Delete(scratch); }
        }
        if (!File.Exists(config))
        {
            throw new InvalidDataException("Plugin configuration is missing: " + RelativePath);
        }
        string target = Path.Combine(ConfigurationDirectory, Path.GetFileName(RelativePath));
        PackagePaths.RejectReparseAncestors(target);
        if (!File.Exists(target))
        {
            string temporary = Path.Combine(ConfigurationDirectory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (FileStream destination = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    source.CopyTo(destination);
                }
                File.Move(temporary, target, overwrite: false);
            }
            catch (IOException) when (File.Exists(target))
            {
                // Another launch staged the file. The hash is checked below.
            }
            finally { File.Delete(temporary); }
        }

        PluginGameLibrary staged = this with { FullPath = target, ConfigurationDirectory = null };
        using FileStream verified = staged.OpenVerified();
        return staged;
    }

    internal FileStream OpenVerified()
    {
        PackagePaths.RejectReparseAncestors(FullPath);
        FileStream file = new(FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!Convert.ToHexStringLower(SHA256.HashData(file)).Equals(Sha256, StringComparison.Ordinal))
                throw new InvalidDataException("Approved game library changed: " + RelativePath);
            file.Position = 0;
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }
}
