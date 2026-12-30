// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core;
using Snap.Hutao.Remastered.Core.Text.Json;
using Snap.Hutao.Remastered.Model.Intrinsic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using MetadataAvatar = Snap.Hutao.Remastered.Model.Metadata.Avatar.Avatar;
using MetadataFetterInfo = Snap.Hutao.Remastered.Model.Metadata.Avatar.FetterInfo;
using MetadataWeapon = Snap.Hutao.Remastered.Model.Metadata.Weapon.Weapon;

namespace Snap.Hutao.Remastered.Service.Metadata.Provider.Embedded;

/// <summary>
/// Built-in offline metadata fallback bundled with the application so wish history, UIGF import/export,
/// and profile picture resolution remain functional even when remote metadata servers are unreachable.
/// Also merges locally discovered official avatars/weapons from <see cref="OfficialMetadataOverlayStore"/>.
/// </summary>
[Service(ServiceLifetime.Singleton, typeof(IMetadataProvider), Key = MetadataSourceKind.Embedded)]
public sealed partial class EmbeddedMetadataProvider : MetadataProviderBase
{
    private const string ResourceNameChs = "Snap.Hutao.Remastered.Metadata.WishMetadata_CHS.zip";
    private const string ResourceNameEn = "Snap.Hutao.Remastered.Metadata.WishMetadata_EN.zip";

    private readonly CultureOptions cultureOptions;
    private readonly JsonSerializerOptions options;

    private volatile string activeResourceName = ResourceNameChs;

    [GeneratedConstructor(CallBaseConstructor = true)]
    public partial EmbeddedMetadataProvider(IServiceProvider serviceProvider);

    /// <inheritdoc/>
    public override MetadataSourceKind Kind
    {
        get => MetadataSourceKind.Embedded;
    }

    public static string GetOverlayFilePath()
    {
        return Path.Combine(HutaoRuntime.DataDirectory, "MetadataOverlay", "catalog_overlay.json");
    }

    /// <inheritdoc/>
    public override async ValueTask<ImmutableArray<T>> FromCacheOrSourceAsync<T>(MetadataCategory category, CancellationToken token = default)
    {
        Verify.Operation(IsInitialized, SH.ServiceMetadataNotInitialized);

        string cacheKey = Cache.CreateKey(category, nameof(ImmutableArray<T>));


        if (Cache.TryGet(cacheKey, out object? value))
        {
            return Unsafe.Unbox<ImmutableArray<T>>(value);
        }


        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        int generation = Cache.Generation;
        ImmutableArray<T> result = await ReadFromArchiveAsync<T>(category, token).ConfigureAwait(false);
        Cache.SetIfCurrent(generation, cacheKey, result);
        return result;
    }

    /// <inheritdoc/>
    protected override ValueTask<bool> InitializeCoreAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        string preferred = string.Equals(cultureOptions.LocaleName, "EN", StringComparison.OrdinalIgnoreCase)
            ? ResourceNameEn
            : ResourceNameChs;

        if (typeof(EmbeddedMetadataProvider).Assembly.GetManifestResourceInfo(preferred) is not null)
        {
            activeResourceName = preferred;
            Logger.LogInformation("Initialized embedded offline metadata fallback ({ResourceName})", preferred);
            return ValueTask.FromResult(true);
        }

        if (typeof(EmbeddedMetadataProvider).Assembly.GetManifestResourceInfo(ResourceNameChs) is not null)
        {
            activeResourceName = ResourceNameChs;
            Logger.LogInformation("Initialized embedded offline metadata fallback ({ResourceName})", ResourceNameChs);
            return ValueTask.FromResult(true);
        }

        Logger.LogWarning("Embedded offline metadata resource was not found in assembly");
        return ValueTask.FromResult(false);
    }

    private async ValueTask<ImmutableArray<T>> ReadFromArchiveAsync<T>(MetadataCategory category, CancellationToken token)
        where T : class
    {
        using Stream? resourceStream = typeof(EmbeddedMetadataProvider).Assembly.GetManifestResourceStream(activeResourceName);
        if (resourceStream is null)
        {
            return [];
        }

        using ZipArchive archive = new(resourceStream, ZipArchiveMode.Read, leaveOpen: false);
        ZipArchiveEntry? entry = archive.GetEntry($"{category.Name}.json");
        if (entry is null)
        {
            Logger.LogDebug("Embedded offline metadata does not include category {Category}; returning empty array", category.Name);
            return [];
        }

        using Stream entryStream = entry.Open();
        ImmutableArray<T> items = await JsonSerialize.DeserializeAsync<ImmutableArray<T>>(entryStream, options, token).ConfigureAwait(false);
        ImmutableArray<T> baseline = items.IsDefault ? [] : items;

        if (typeof(T) == typeof(MetadataAvatar) && string.Equals(category.Name, MetadataCategories.Avatar.Name, StringComparison.Ordinal))
        {
            ImmutableArray<MetadataAvatar> mergedAvatars = MergeAvatarOverlay(Unsafe.As<ImmutableArray<T>, ImmutableArray<MetadataAvatar>>(ref baseline));
            return Unsafe.As<ImmutableArray<MetadataAvatar>, ImmutableArray<T>>(ref mergedAvatars);
        }

        if (typeof(T) == typeof(MetadataWeapon) && string.Equals(category.Name, MetadataCategories.Weapon.Name, StringComparison.Ordinal))
        {
            ImmutableArray<MetadataWeapon> mergedWeapons = MergeWeaponOverlay(Unsafe.As<ImmutableArray<T>, ImmutableArray<MetadataWeapon>>(ref baseline));
            return Unsafe.As<ImmutableArray<MetadataWeapon>, ImmutableArray<T>>(ref mergedWeapons);
        }

        return baseline;
    }

    private ImmutableArray<MetadataAvatar> MergeAvatarOverlay(ImmutableArray<MetadataAvatar> baseline)
    {
        OfficialMetadataOverlayDocument overlay = OfficialMetadataOverlayStore.TryLoad(GetOverlayFilePath());
        if (overlay.Avatars.Count == 0)
        {
            return baseline;
        }

        HashSet<uint> existingIds = [.. baseline.Select(static a => (uint)a.Id)];
        HashSet<string> existingNames = new(baseline.Select(static a => a.Name), StringComparer.Ordinal);

        ImmutableArray<MetadataAvatar>.Builder builder = ImmutableArray.CreateBuilder<MetadataAvatar>(baseline.Length + overlay.Avatars.Count);
        builder.AddRange(baseline);

        int mergedCount = 0;
        foreach (OfficialOverlayAvatarEntry entry in overlay.Avatars)
        {
            if (OfficialMetadataOverlayStore.IsMasterAvatarId(entry.Id)
                || entry.Quality is not (4 or 5)
                || string.IsNullOrWhiteSpace(entry.Name)
                || existingIds.Contains(entry.Id)
                || existingNames.Contains(entry.Name))
            {
                continue;
            }

            string icon = OfficialMetadataOverlayStore.IsValidIconKey(entry.Icon)
                ? entry.Icon
                : OfficialMetadataOverlayStore.BuildSyntheticAvatarIconName(entry.Id);

            MetadataAvatar avatar = new()
            {
                Id = entry.Id,
                PromoteId = entry.Id,
                Sort = entry.Id,
                Body = BodyType.BODY_NONE,
                Icon = icon,
                SideIcon = icon,
                Name = entry.Name,
                Description = string.Empty,
                BeginTime = overlay.UpdatedAtUtc == default ? DateTimeOffset.UtcNow : overlay.UpdatedAtUtc,
                Quality = (QualityType)entry.Quality,
                Weapon = (WeaponType)entry.WeaponType,
                FetterInfo = new MetadataFetterInfo
                {
                    Title = string.Empty,
                    Detail = string.Empty,
                    Native = string.Empty,
                    VisionBefore = MapElementAttrIdToLocalizedVision(entry.ElementAttrId),
                    ConstellationBefore = string.Empty,
                    CvChinese = string.Empty,
                    CvJapanese = string.Empty,
                    CvEnglish = string.Empty,
                    CvKorean = string.Empty,
                },
            };

            avatar.OnDeserialized();
            builder.Add(avatar);
            existingIds.Add(entry.Id);
            existingNames.Add(entry.Name);
            mergedCount++;
        }

        if (mergedCount > 0)
        {
            Logger.LogInformation("Merged {Count} dynamically discovered official avatars into embedded metadata", mergedCount);
        }

        return builder.ToImmutable();
    }

    private ImmutableArray<MetadataWeapon> MergeWeaponOverlay(ImmutableArray<MetadataWeapon> baseline)
    {
        OfficialMetadataOverlayDocument overlay = OfficialMetadataOverlayStore.TryLoad(GetOverlayFilePath());
        if (overlay.Weapons.Count == 0)
        {
            return baseline;
        }

        HashSet<uint> existingIds = [.. baseline.Select(static w => (uint)w.Id)];
        HashSet<string> existingNames = new(baseline.Select(static w => w.Name), StringComparer.Ordinal);

        ImmutableArray<MetadataWeapon>.Builder builder = ImmutableArray.CreateBuilder<MetadataWeapon>(baseline.Length + overlay.Weapons.Count);
        builder.AddRange(baseline);

        int mergedCount = 0;
        foreach (OfficialOverlayWeaponEntry entry in overlay.Weapons)
        {
            if (entry.RankLevel is not (3 or 4 or 5)
                || string.IsNullOrWhiteSpace(entry.Name)
                || existingIds.Contains(entry.Id)
                || existingNames.Contains(entry.Name))
            {
                continue;
            }

            string icon = OfficialMetadataOverlayStore.IsValidIconKey(entry.Icon)
                ? entry.Icon
                : OfficialMetadataOverlayStore.BuildSyntheticWeaponIconName(entry.Id);

            builder.Add(new()
            {
                Id = entry.Id,
                PromoteId = entry.Id,
                Sort = entry.Id,
                WeaponType = (WeaponType)entry.WeaponType,
                RankLevel = (QualityType)entry.RankLevel,
                Name = entry.Name,
                Description = string.Empty,
                Icon = icon,
                AwakenIcon = icon,
            });
            existingIds.Add(entry.Id);
            existingNames.Add(entry.Name);
            mergedCount++;
        }

        if (mergedCount > 0)
        {
            Logger.LogInformation("Merged {Count} dynamically discovered official weapons into embedded metadata", mergedCount);
        }

        return builder.ToImmutable();
    }

    private static string MapElementAttrIdToLocalizedVision(int elementAttrId)
    {
        return elementAttrId switch
        {
            1 => SH.ModelIntrinsicElementNameFire,
            2 => SH.ModelIntrinsicElementNameWind,
            3 => SH.ModelIntrinsicElementNameRock,
            4 => SH.ModelIntrinsicElementNameGrass,
            5 => SH.ModelIntrinsicElementNameElec,
            6 => SH.ModelIntrinsicElementNameWater,
            7 => SH.ModelIntrinsicElementNameIce,
            _ => string.Empty,
        };
    }
}
