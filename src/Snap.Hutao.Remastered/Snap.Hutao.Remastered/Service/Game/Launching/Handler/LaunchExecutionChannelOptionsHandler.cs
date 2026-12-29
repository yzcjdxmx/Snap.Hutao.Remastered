// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core.ExceptionService;
using Snap.Hutao.Remastered.Core.IO.Ini;
using Snap.Hutao.Remastered.Service.Game.Configuration;
using Snap.Hutao.Remastered.Service.Game.FileSystem;
using Snap.Hutao.Remastered.Service.Game.Launching.Context;
using System.IO;
using System.Runtime.InteropServices;

namespace Snap.Hutao.Remastered.Service.Game.Launching.Handler;

public sealed class LaunchExecutionChannelOptionsHandler : AbstractLaunchExecutionHandler
{
    public override ValueTask BeforeAsync(BeforeLaunchExecutionContext context)
    {
        string configPath = context.FileSystem.GameConfigurationFilePath;

        IniElement[]? elements;
        try
        {
            elements = ImmutableCollectionsMarshal.AsArray(IniSerializer.DeserializeFromFile(configPath));
            ArgumentNullException.ThrowIfNull(elements);
        }
        catch (FileNotFoundException fnfEx)
        {
            return ValueTask.FromException(HutaoException.NotSupported(SH.FormatServiceGameSetMultiChannelConfigFileNotFound(configPath), fnfEx));
        }
        catch (DirectoryNotFoundException dnfEx)
        {
            return ValueTask.FromException(HutaoException.NotSupported(SH.FormatServiceGameSetMultiChannelConfigFileNotFound(configPath), dnfEx));
        }
        catch (UnauthorizedAccessException uaEx)
        {
            return ValueTask.FromException(HutaoException.NotSupported(SH.ServiceGameSetMultiChannelUnauthorizedAccess, uaEx));
        }

        UpdateChannelOptionsFromTargetLaunchScheme(elements, context);

        if (context.TryGetOption(LaunchExecutionOptionsKey.ChannelOptionsChanged, out bool changed) && changed)
        {
            // Do not change config.ini until both manifests, the game files and the channel SDK are ready.
            context.ApplyChannelOptions = transaction =>
            {
                string staged = Path.Combine(transaction.NewStage(), "config.ini");
                IniSerializer.SerializeToFile(staged, elements);
                transaction.Move(staged, configPath);
            };
        }

        return ValueTask.CompletedTask;
    }

    private static void UpdateChannelOptionsFromTargetLaunchScheme(IniElement[] elements, BeforeLaunchExecutionContext context)
    {
        foreach (ref IniElement element in elements.AsSpan())
        {
            if (element is not IniParameter parameter)
            {
                continue;
            }

            switch (parameter.Key)
            {
                case ChannelOptions.ChannelName:
                    {
                        element = parameter.WithValue(context.TargetScheme.Channel.ToString("D"), out bool changed);
                        context.TryGetOption(LaunchExecutionOptionsKey.ChannelOptionsChanged, out bool previous);
                        context.SetOption(LaunchExecutionOptionsKey.ChannelOptionsChanged, changed || previous);
                        continue;
                    }

                case ChannelOptions.SubChannelName:
                    {
                        element = parameter.WithValue(context.TargetScheme.SubChannel.ToString("D"), out bool changed);
                        context.TryGetOption(LaunchExecutionOptionsKey.ChannelOptionsChanged, out bool previous);
                        context.SetOption(LaunchExecutionOptionsKey.ChannelOptionsChanged, changed || previous);
                        continue;
                    }
            }
        }
    }
}
