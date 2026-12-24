// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Model.Primitive;
using Snap.Hutao.Remastered.Service.Metadata.ContextAbstraction;
using Snap.Hutao.Remastered.ViewModel.Complex;
using Snap.Hutao.Remastered.ViewModel.SpiralAbyss;
using Snap.Hutao.Remastered.ViewModel.Wiki;
using Snap.Hutao.Remastered.Web.Hutao.SpiralAbyss;
using System.Collections.Immutable;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using AvatarView = Snap.Hutao.Remastered.ViewModel.Complex.AvatarView;

namespace Snap.Hutao.Remastered.Service.Hutao;

[Service(ServiceLifetime.Singleton, typeof(IHutaoSpiralAbyssStatisticsCache))]
public sealed partial class HutaoSpiralAbyssStatisticsCache : StatisticsCache, IHutaoSpiralAbyssStatisticsCache
{
    private static readonly TimeSpan CollocationRequestTimeout = TimeSpan.FromSeconds(8);

    private readonly IServiceProvider serviceProvider;
    private readonly ILogger<HutaoSpiralAbyssStatisticsCache> logger;

    [GeneratedConstructor]
    public partial HutaoSpiralAbyssStatisticsCache(IServiceProvider serviceProvider);

    public ImmutableArray<AvatarRankView> AvatarUsageRanks { get; set; } = [];

    public ImmutableArray<AvatarRankView> AvatarAppearanceRanks { get; set; } = [];

    public ImmutableArray<AvatarConstellationInfoView> AvatarConstellationInfos { get; set; } = [];

    public ImmutableArray<TeamAppearanceView> TeamAppearances { get; set; } = [];

    public Overview? Overview { get; set; }

    public ImmutableDictionary<AvatarId, AvatarCollocationView>? AvatarCollocations { get; set; }

    public ImmutableDictionary<WeaponId, WeaponCollocationView>? WeaponCollocations { get; set; }

    public ValueTask InitializeForSpiralAbyssViewAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        return InitializeForTypeAsync<SpiralAbyssViewModel, HutaoSpiralAbyssStatisticsMetadataContext>(context, context =>
        {
            ReadOnlySpan<Task> tasks =
            [
                AvatarAppearanceRankAsync(context),
                AvatarUsageRanksAsync(context),
                AvatarConstellationInfosAsync(context),
                TeamAppearancesAsync(context),
                OverviewAsync(),
            ];

            return Task.WhenAll(tasks);
        });
    }

    public ValueTask InitializeForWikiAvatarViewAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        return InitializeForTypeAsync<WikiAvatarViewModel, HutaoSpiralAbyssStatisticsMetadataContext>(context, AvatarCollocationsAsync);
    }

    public ValueTask InitializeForWikiWeaponViewAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        return InitializeForTypeAsync<WikiWeaponViewModel, HutaoSpiralAbyssStatisticsMetadataContext>(context, WeaponCollocationsAsync);
    }

    [SuppressMessage("", "SH003")]
    private async Task AvatarCollocationsAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        IReadOnlyList<AvatarCollocation> raw, rawLast;
        using CancellationTokenSource timeout = new(CollocationRequestTimeout);
        try
        {
            using IServiceScope scope = serviceProvider.CreateScope();
            IHutaoSpiralAbyssService hutaoService = scope.ServiceProvider.GetRequiredService<IHutaoSpiralAbyssService>();
            raw = await hutaoService.GetAvatarCollocationsAsync(false, timeout.Token).ConfigureAwait(false);
            rawLast = await hutaoService.GetAvatarCollocationsAsync(true, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            logger.LogWarning("Hutao avatar collocation statistics timed out after {TimeoutSeconds} seconds. Loading the wiki without optional collocation data.", CollocationRequestTimeout.TotalSeconds);
            AvatarCollocations = ImmutableDictionary<AvatarId, AvatarCollocationView>.Empty;
            return;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            logger.LogWarning(exception, "Hutao avatar collocation statistics are unavailable. Loading the wiki without optional collocation data.");
            AvatarCollocations = ImmutableDictionary<AvatarId, AvatarCollocationView>.Empty;
            return;
        }

        AvatarCollocations = CurrentJoinLast(raw, rawLast, data => data.AvatarId, (raw, rawLast) => new AvatarCollocationView
        {
            AvatarId = raw.AvatarId,
            Avatars = [.. CurrentJoinLast(raw.Avatars, rawLast?.Avatars, data => data.Item, (avatar, avatarLast) => new AvatarView(context.GetAvatar(avatar.Item), avatar.Rate, avatarLast?.Rate))],
            Weapons = [.. CurrentJoinLast(raw.Weapons, rawLast?.Weapons, data => data.Item, (weapon, weaponLast) => new WeaponView(context.GetWeapon(weapon.Item), weapon.Rate, weaponLast?.Rate))],
            ReliquarySets = [.. CurrentJoinLast(raw.Reliquaries, rawLast?.Reliquaries, data => data.Item, (relic, relicLast) => new ReliquarySetView(context.ExtendedIdReliquarySetMap, relic, relicLast))],
        }).ToImmutableDictionary(a => a.AvatarId);
    }

    [SuppressMessage("", "SH003")]
    private async Task WeaponCollocationsAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        IReadOnlyList<WeaponCollocation> raw, rawLast;
        using CancellationTokenSource timeout = new(CollocationRequestTimeout);
        try
        {
            using IServiceScope scope = serviceProvider.CreateScope();
            IHutaoSpiralAbyssService hutaoService = scope.ServiceProvider.GetRequiredService<IHutaoSpiralAbyssService>();
            raw = await hutaoService.GetWeaponCollocationsAsync(false, timeout.Token).ConfigureAwait(false);
            rawLast = await hutaoService.GetWeaponCollocationsAsync(true, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            logger.LogWarning("Hutao weapon collocation statistics timed out after {TimeoutSeconds} seconds. Loading the wiki without optional collocation data.", CollocationRequestTimeout.TotalSeconds);
            WeaponCollocations = ImmutableDictionary<WeaponId, WeaponCollocationView>.Empty;
            return;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException)
        {
            logger.LogWarning(exception, "Hutao weapon collocation statistics are unavailable. Loading the wiki without optional collocation data.");
            WeaponCollocations = ImmutableDictionary<WeaponId, WeaponCollocationView>.Empty;
            return;
        }

        WeaponCollocations = CurrentJoinLast(raw, rawLast, data => data.WeaponId, (raw, rawLast) => new WeaponCollocationView
        {
            WeaponId = raw.WeaponId,
            Avatars = [.. CurrentJoinLast(raw.Avatars, rawLast?.Avatars, data => data.Item, (avatar, avatarLast) => new AvatarView(context.GetAvatar(avatar.Item), avatar.Rate, avatarLast?.Rate))],
        }).ToImmutableDictionary(w => w.WeaponId);
    }

    [SuppressMessage("", "SH003")]
    private async Task AvatarAppearanceRankAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        IReadOnlyList<AvatarAppearanceRank> raw, rawLast;
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            IHutaoSpiralAbyssService hutaoService = scope.ServiceProvider.GetRequiredService<IHutaoSpiralAbyssService>();
            raw = await hutaoService.GetAvatarAppearanceRanksAsync(false).ConfigureAwait(false);
            rawLast = await hutaoService.GetAvatarAppearanceRanksAsync(true).ConfigureAwait(false);
        }

        AvatarAppearanceRanks =
        [
            .. CurrentJoinLast(raw.OrderByDescending(r => r.Floor), rawLast, data => data.Floor, (raw, rawLast) => new AvatarRankView
            {
                Floor = SH.FormatModelBindingHutaoComplexRankFloor(raw.Floor),
                Avatars = [..CurrentJoinLast(raw.Ranks.SortByDescending(r => r.Rate), rawLast?.Ranks, data => data.Item, (rank, rankLast) => new AvatarView(context.GetAvatar(rank.Item), rank.Rate, rankLast?.Rate))],
            })
        ];
    }

    [SuppressMessage("", "SH003")]
    private async Task AvatarUsageRanksAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        IReadOnlyList<AvatarUsageRank> raw, rawLast;
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            IHutaoSpiralAbyssService hutaoService = scope.ServiceProvider.GetRequiredService<IHutaoSpiralAbyssService>();
            raw = await hutaoService.GetAvatarUsageRanksAsync(false).ConfigureAwait(false);
            rawLast = await hutaoService.GetAvatarUsageRanksAsync(true).ConfigureAwait(false);
        }

        AvatarUsageRanks =
        [
            .. CurrentJoinLast(raw.OrderByDescending(r => r.Floor), rawLast, data => data.Floor, (raw, rawLast) => new AvatarRankView
            {
                Floor = SH.FormatModelBindingHutaoComplexRankFloor(raw.Floor),
                Avatars = [.. CurrentJoinLast(raw.Ranks.SortByDescending(r => r.Rate), rawLast?.Ranks, data => data.Item, (rank, rankLast) => new AvatarView(context.GetAvatar(rank.Item), rank.Rate, rankLast?.Rate))],
            })
        ];
    }

    [SuppressMessage("", "SH003")]
    private async Task AvatarConstellationInfosAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        IReadOnlyList<AvatarConstellationInfo> raw, rawLast;
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            IHutaoSpiralAbyssService hutaoService = scope.ServiceProvider.GetRequiredService<IHutaoSpiralAbyssService>();
            raw = await hutaoService.GetAvatarConstellationInfosAsync(false).ConfigureAwait(false);
            rawLast = await hutaoService.GetAvatarConstellationInfosAsync(true).ConfigureAwait(false);
        }

        AvatarConstellationInfos =
        [
            .. CurrentJoinLast(raw.OrderBy(i => i.HoldingRate), rawLast, data => data.AvatarId, (raw, rawLast) => new AvatarConstellationInfoView(context.GetAvatar(raw.AvatarId), raw.HoldingRate, rawLast?.HoldingRate)
            {
                Rates = [.. CurrentJoinLast(raw.Constellations, rawLast?.Constellations, data => data.Item, (rate, rateLast) => new RateAndDelta(rate.Rate, rateLast?.Rate))],
            })
        ];
    }

    [SuppressMessage("", "SH003")]
    private async Task TeamAppearancesAsync(HutaoSpiralAbyssStatisticsMetadataContext context)
    {
        IReadOnlyList<TeamAppearance> teamAppearancesRaw;
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            IHutaoSpiralAbyssService hutaoService = scope.ServiceProvider.GetRequiredService<IHutaoSpiralAbyssService>();
            teamAppearancesRaw = await hutaoService.GetTeamAppearancesAsync().ConfigureAwait(false);
        }

        TeamAppearances = [.. teamAppearancesRaw.OrderByDescending(t => t.Floor).Select(team => new TeamAppearanceView(team, context.IdAvatarMap))];
    }

    [SuppressMessage("", "SH003")]
    private async Task OverviewAsync()
    {
        using (IServiceScope scope = serviceProvider.CreateScope())
        {
            IHutaoSpiralAbyssService hutaoService = scope.ServiceProvider.GetRequiredService<IHutaoSpiralAbyssService>();
            Overview = await hutaoService.GetOverviewAsync().ConfigureAwait(false);
        }
    }
}
