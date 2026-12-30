// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core.Caching;
using Snap.Hutao.Remastered.Core.Diagnostics;
using Snap.Hutao.Remastered.Service.Metadata;
using Snap.Hutao.Remastered.Service.Metadata.Provider.Embedded;
using Snap.Hutao.Remastered.Web.Endpoint.Hutao;
using Snap.Hutao.Remastered.Web.Hoyolab.Takumi.Event.Calculate;
using System.Collections.Immutable;
using System.IO;
using System.Net.Http;
using System.Net.Mime;
using CalculateAvatar = Snap.Hutao.Remastered.Web.Hoyolab.Takumi.Event.Calculate.Avatar;
using CalculateWeapon = Snap.Hutao.Remastered.Web.Hoyolab.Takumi.Event.Calculate.Weapon;
using MetadataAvatar = Snap.Hutao.Remastered.Model.Metadata.Avatar.Avatar;
using MetadataWeapon = Snap.Hutao.Remastered.Model.Metadata.Weapon.Weapon;

namespace Snap.Hutao.Remastered.Service.GachaLog;

public interface IOfficialWishIconSyncService
{
    event Action? IconsUpdated;

    ValueTask<int> EnsureIconsCachedAsync(CancellationToken token = default);

    ValueTask<int> EnsureIconsCachedAsync(bool forceCatalogRefresh, CancellationToken token = default);
}

/// <summary>
/// Automatically populates local ImageCache entries for wish character &amp; weapon icons
/// and dynamically discovers newly released official characters &amp; weapons directly from
/// MiHoYo / HoYoLAB public calculator APIs (no login/cookie required, no third-party servers).
/// Concurrent callers share a single in-flight sync task and receive the real downloaded count;
/// UI listeners are notified as soon as catalog updates or icon downloads complete.
/// </summary>
[Service(ServiceLifetime.Singleton, typeof(IOfficialWishIconSyncService))]
public sealed partial class OfficialWishIconSyncService : IOfficialWishIconSyncService
{
    private const int MaxConcurrentDownloads = 8;
    private static readonly TimeSpan PerImageTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan CatalogRefreshInterval = TimeSpan.FromHours(24);

    private readonly IServiceProvider serviceProvider;
    private readonly IMetadataService metadataService;
    private readonly IImageCache imageCache;
    private readonly IHttpClientFactory httpClientFactory;
    private readonly ILogger<OfficialWishIconSyncService> logger;

    private readonly Lock syncLock = new();
    private Task<int>? activeSyncTask;
    private bool activeSyncForcedCatalogRefresh;
    private DateTimeOffset lastListFailureUtc = DateTimeOffset.MinValue;

    [GeneratedConstructor]
    public partial OfficialWishIconSyncService(IServiceProvider serviceProvider);

    public event Action? IconsUpdated;

    public ValueTask<int> EnsureIconsCachedAsync(CancellationToken token = default)
    {
        return EnsureIconsCachedAsync(forceCatalogRefresh: false, token);
    }

    public ValueTask<int> EnsureIconsCachedAsync(bool forceCatalogRefresh, CancellationToken token = default)
    {
        Task<int> sharedTask;
        lock (syncLock)
        {
            if (activeSyncTask is { IsCompleted: false } inFlight && (!forceCatalogRefresh || activeSyncForcedCatalogRefresh))
            {
                sharedTask = inFlight;
            }
            else if (activeSyncTask is { IsCompleted: false } previousInFlight)
            {
                activeSyncForcedCatalogRefresh = true;
                sharedTask = ChainForcedSyncAsync(previousInFlight, XamlApplicationLifetime.ShutdownToken);
                activeSyncTask = sharedTask;
            }
            else
            {
                activeSyncForcedCatalogRefresh = forceCatalogRefresh;
                sharedTask = RunAndClearAsync(forceCatalogRefresh, XamlApplicationLifetime.ShutdownToken);
                activeSyncTask = sharedTask;
            }
        }

        return new(token.CanBeCanceled ? sharedTask.WaitAsync(token) : sharedTask);
    }

    private async Task<int> ChainForcedSyncAsync(Task<int> previousInFlight, CancellationToken token)
    {
        try
        {
            _ = await previousInFlight.ConfigureAwait(false);
        }
        catch
        {
            // Continue into forced catalog sync even if the earlier background pass failed.
        }

        return await RunAndClearAsync(forceCatalogRefresh: true, token).ConfigureAwait(false);
    }

    private async Task<int> RunAndClearAsync(bool forceCatalogRefresh, CancellationToken token)
    {
        try
        {
            return await RunSyncCoreAsync(forceCatalogRefresh, token).ConfigureAwait(false);
        }
        finally
        {
            lock (syncLock)
            {
                activeSyncTask = null;
                activeSyncForcedCatalogRefresh = false;
            }
        }
    }

    private async Task<int> RunSyncCoreAsync(bool forceCatalogRefresh, CancellationToken token)
    {
        try
        {
            if (!metadataService.IsInitialized)
            {
                bool ok = await metadataService.InitializeOfflineAsync(token).ConfigureAwait(false);
                if (!ok)
                {
                    StartupDiagnostics.Write("OfficialWishIconSync: offline metadata unavailable; skipped");
                    return 0;
                }
            }

            ImmutableArray<MetadataAvatar> avatars = await metadataService.FromCacheOrSourceAsync<MetadataAvatar>(MetadataCategories.Avatar, token).ConfigureAwait(false);
            ImmutableArray<MetadataWeapon> weapons = await metadataService.FromCacheOrSourceAsync<MetadataWeapon>(MetadataCategories.Weapon, token).ConfigureAwait(false);

            string overlayPath = EmbeddedMetadataProvider.GetOverlayFilePath();
            OfficialMetadataOverlayDocument existingOverlay = OfficialMetadataOverlayStore.TryLoad(overlayPath);
            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

            Dictionary<uint, IconCacheTarget> missingAvatars = CollectMissingAvatars(avatars);
            Dictionary<uint, IconCacheTarget> missingWeapons = CollectMissingWeapons(weapons);
            bool needCatalogSync = forceCatalogRefresh || OfficialMetadataOverlayStore.IsRefreshDue(existingOverlay, nowUtc, CatalogRefreshInterval);

            StartupDiagnostics.Write($"OfficialWishIconSync: scan avatars={avatars.Length} missing={missingAvatars.Count}, weapons={weapons.Length} missing={missingWeapons.Count}, catalogSync={needCatalogSync} (forced={forceCatalogRefresh})");

            if (missingAvatars.Count == 0 && missingWeapons.Count == 0 && !needCatalogSync)
            {
                return 0;
            }

            if (!forceCatalogRefresh && nowUtc - lastListFailureUtc < FailureBackoff)
            {
                return 0;
            }

            logger.LogInformation(
                "Official wish icon & catalog sync starting: {MissingAvatars} missing avatars, {MissingWeapons} missing weapons, catalogSync={CatalogSync}",
                missingAvatars.Count,
                missingWeapons.Count,
                needCatalogSync);

            ImmutableArray<CalculateAvatar> officialAvatars = [];
            ImmutableArray<CalculateWeapon> officialWeapons = [];

            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                CalculateClient calculateClient = scope.ServiceProvider.GetRequiredService<CalculateClient>();

                if (missingAvatars.Count > 0 || needCatalogSync)
                {
                    officialAvatars = await FetchOfficialAvatarsWithFallbackAsync(calculateClient, token).ConfigureAwait(false);
                }

                if (missingWeapons.Count > 0 || needCatalogSync)
                {
                    officialWeapons = await FetchOfficialWeaponsWithFallbackAsync(calculateClient, token).ConfigureAwait(false);
                }
            }

            bool catalogChanged = false;
            if (needCatalogSync && (!officialAvatars.IsDefaultOrEmpty || !officialWeapons.IsDefaultOrEmpty))
            {
                catalogChanged = TryPersistCatalogOverlay(overlayPath, existingOverlay, avatars, weapons, officialAvatars, officialWeapons, nowUtc);
                if (catalogChanged)
                {
                    metadataService.ClearCache();
                    avatars = await metadataService.FromCacheOrSourceAsync<MetadataAvatar>(MetadataCategories.Avatar, token).ConfigureAwait(false);
                    weapons = await metadataService.FromCacheOrSourceAsync<MetadataWeapon>(MetadataCategories.Weapon, token).ConfigureAwait(false);
                    missingAvatars = CollectMissingAvatars(avatars);
                    missingWeapons = CollectMissingWeapons(weapons);
                }
            }

            List<(IconCacheTarget Target, Uri OfficialUrl)> avatarQueue = [];
            List<(IconCacheTarget Target, Uri OfficialUrl)> weaponQueue = [];

            if (missingAvatars.Count > 0 && !officialAvatars.IsDefaultOrEmpty)
            {
                foreach (CalculateAvatar entry in officialAvatars)
                {
                    if (missingAvatars.Remove(entry.Id, out IconCacheTarget target)
                        && OfficialWishIconValidator.IsAllowedOfficialIconUrl(entry.Icon))
                    {
                        avatarQueue.Add((target, entry.Icon));
                    }
                }
            }

            if (missingWeapons.Count > 0 && !officialWeapons.IsDefaultOrEmpty)
            {
                foreach (CalculateWeapon entry in officialWeapons)
                {
                    if (missingWeapons.Remove(entry.Id, out IconCacheTarget target)
                        && OfficialWishIconValidator.IsAllowedOfficialIconUrl(entry.Icon))
                    {
                        weaponQueue.Add((target, entry.Icon));
                    }
                }
            }

            if (avatarQueue.Count == 0 && weaponQueue.Count == 0)
            {
                if (catalogChanged)
                {
                    NotifyIconsUpdated();
                    return 0;
                }

                if (officialAvatars.IsDefaultOrEmpty && officialWeapons.IsDefaultOrEmpty)
                {
                    lastListFailureUtc = DateTimeOffset.UtcNow;
                    logger.LogWarning("Official wish icon sync received no matching official icon URLs; backing off for {Minutes}m", FailureBackoff.TotalMinutes);
                    StartupDiagnostics.Write("OfficialWishIconSync: official list returned 0 matching URLs; backing off");
                }

                return 0;
            }

            using HttpClient httpClient = httpClientFactory.CreateClient();
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://webstatic.mihoyo.com/");

            int totalSaved = 0;
            int totalFailed = 0;
            bool notified = false;

            // Download avatars first and notify listeners immediately so character grids render quickly.
            if (avatarQueue.Count > 0)
            {
                (int avatarsSaved, int avatarsFailed) = await DownloadBatchAsync(httpClient, avatarQueue, token).ConfigureAwait(false);
                totalSaved += avatarsSaved;
                totalFailed += avatarsFailed;
                if (avatarsSaved > 0 || catalogChanged)
                {
                    NotifyIconsUpdated();
                    notified = true;
                }
            }

            if (weaponQueue.Count > 0)
            {
                (int weaponsSaved, int weaponsFailed) = await DownloadBatchAsync(httpClient, weaponQueue, token).ConfigureAwait(false);
                totalSaved += weaponsSaved;
                totalFailed += weaponsFailed;
                if (weaponsSaved > 0 || (catalogChanged && !notified))
                {
                    NotifyIconsUpdated();
                    notified = true;
                }
            }

            if (catalogChanged && !notified)
            {
                NotifyIconsUpdated();
            }

            if (totalSaved == 0 && totalFailed > 0)
            {
                lastListFailureUtc = DateTimeOffset.UtcNow;
            }

            logger.LogInformation(
                "Official wish icon sync completed: {Downloaded} saved, {Failed} failed (avatarsQueued={AvatarsQueued}, weaponsQueued={WeaponsQueued}, catalogChanged={CatalogChanged})",
                totalSaved,
                totalFailed,
                avatarQueue.Count,
                weaponQueue.Count,
                catalogChanged);
            StartupDiagnostics.Write($"OfficialWishIconSync: completed saved={totalSaved}, failed={totalFailed}, avatarsQueued={avatarQueue.Count}, weaponsQueued={weaponQueue.Count}, catalogChanged={catalogChanged}");

            return totalSaved;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            lastListFailureUtc = DateTimeOffset.UtcNow;
            logger.LogWarning(ex, "Official wish icon sync encountered an error");
            StartupDiagnostics.Write($"OfficialWishIconSync: error {ex.GetType().Name}: {ex.Message}");
            return 0;
        }
    }

    private bool TryPersistCatalogOverlay(
        string overlayPath,
        OfficialMetadataOverlayDocument existingOverlay,
        ImmutableArray<MetadataAvatar> currentAvatars,
        ImmutableArray<MetadataWeapon> currentWeapons,
        ImmutableArray<CalculateAvatar> officialAvatars,
        ImmutableArray<CalculateWeapon> officialWeapons,
        DateTimeOffset nowUtc)
    {
        try
        {
            HashSet<uint> existingOverlayAvatarIds = [.. existingOverlay.Avatars.Select(static a => a.Id)];
            HashSet<uint> embeddedAvatarIds = [];
            HashSet<string> embeddedAvatarNames = new(StringComparer.Ordinal);
            foreach (MetadataAvatar avatar in currentAvatars)
            {
                if (!existingOverlayAvatarIds.Contains(avatar.Id))
                {
                    embeddedAvatarIds.Add(avatar.Id);
                    embeddedAvatarNames.Add(avatar.Name);
                }
            }

            HashSet<uint> existingOverlayWeaponIds = [.. existingOverlay.Weapons.Select(static w => w.Id)];
            HashSet<uint> embeddedWeaponIds = [];
            HashSet<string> embeddedWeaponNames = new(StringComparer.Ordinal);
            foreach (MetadataWeapon weapon in currentWeapons)
            {
                if (!existingOverlayWeaponIds.Contains(weapon.Id))
                {
                    embeddedWeaponIds.Add(weapon.Id);
                    embeddedWeaponNames.Add(weapon.Name);
                }
            }

            IEnumerable<OfficialOverlayAvatarEntry> discoveredAvatars = officialAvatars.IsDefaultOrEmpty
                ? []
                : officialAvatars.Select(static a => new OfficialOverlayAvatarEntry
                {
                    Id = a.Id,
                    Name = a.Name ?? string.Empty,
                    Quality = (int)a.AvatarLevel,
                    WeaponType = (int)a.WeaponCatId,
                    ElementAttrId = (int)a.ElementAttrId,
                    Icon = OfficialMetadataOverlayStore.BuildSyntheticAvatarIconName(a.Id),
                });

            IEnumerable<OfficialOverlayWeaponEntry> discoveredWeapons = officialWeapons.IsDefaultOrEmpty
                ? []
                : officialWeapons.Select(static w => new OfficialOverlayWeaponEntry
                {
                    Id = w.Id,
                    Name = w.Name ?? string.Empty,
                    RankLevel = w.WeaponLevel,
                    WeaponType = w.WeaponCatId,
                    Icon = OfficialMetadataOverlayStore.BuildSyntheticWeaponIconName(w.Id),
                });

            DateTimeOffset effectiveTimestamp = !officialAvatars.IsDefaultOrEmpty && !officialWeapons.IsDefaultOrEmpty
                ? nowUtc
                : existingOverlay.UpdatedAtUtc;

            OfficialMetadataOverlayMergeResult merged = OfficialMetadataOverlayStore.MergeDiscoveredItems(
                existingOverlay,
                embeddedAvatarIds,
                embeddedAvatarNames,
                discoveredAvatars,
                embeddedWeaponIds,
                embeddedWeaponNames,
                discoveredWeapons,
                effectiveTimestamp);

            OfficialMetadataOverlayStore.SaveAtomic(overlayPath, merged.Document);
            if (merged.HasCatalogChanges)
            {
                logger.LogInformation(
                    "Official metadata overlay updated: +{AddedAvatars} avatars, +{AddedWeapons} weapons, -{Pruned} pruned",
                    merged.AddedAvatars,
                    merged.AddedWeapons,
                    merged.PrunedEntries);
                StartupDiagnostics.Write($"OfficialWishIconSync: overlay updated +{merged.AddedAvatars} avatars, +{merged.AddedWeapons} weapons, -{merged.PrunedEntries} pruned");
            }

            return merged.HasCatalogChanges;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed persisting official metadata overlay");
            StartupDiagnostics.Write($"OfficialWishIconSync: overlay persist error {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private async ValueTask<(int Saved, int Failed)> DownloadBatchAsync(HttpClient httpClient, List<(IconCacheTarget Target, Uri OfficialUrl)> queue, CancellationToken token)
    {
        int saved = 0;
        int failed = 0;

        ParallelOptions parallelOptions = new()
        {
            MaxDegreeOfParallelism = MaxConcurrentDownloads,
            CancellationToken = token,
        };

        await Parallel.ForEachAsync(queue, parallelOptions, async (item, ct) =>
        {
            bool ok = await TryDownloadAndStoreAsync(httpClient, item.Target, item.OfficialUrl, ct).ConfigureAwait(false);
            if (ok)
            {
                Interlocked.Increment(ref saved);
            }
            else
            {
                Interlocked.Increment(ref failed);
            }
        }).ConfigureAwait(false);

        return (saved, failed);
    }

    private void NotifyIconsUpdated()
    {
        try
        {
            IconsUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "IconsUpdated listener threw an exception");
        }
    }

    private Dictionary<uint, IconCacheTarget> CollectMissingAvatars(ImmutableArray<MetadataAvatar> avatars)
    {
        Dictionary<uint, IconCacheTarget> missing = [];
        foreach (MetadataAvatar avatar in avatars)
        {
            if (string.IsNullOrWhiteSpace(avatar.Icon))
            {
                continue;
            }

            string fileName = $"{avatar.Icon}.png";
            Uri cacheUri = StaticResourcesEndpoints.StaticRaw("AvatarIcon", fileName).ToUri();
            if (imageCache.TryGetExistingFile(cacheUri) is not { HasValue: true })
            {
                missing.TryAdd(avatar.Id, new("AvatarIcon", fileName));
            }
        }

        return missing;
    }

    private Dictionary<uint, IconCacheTarget> CollectMissingWeapons(ImmutableArray<MetadataWeapon> weapons)
    {
        Dictionary<uint, IconCacheTarget> missing = [];
        foreach (MetadataWeapon weapon in weapons)
        {
            // Only 3/4/5-star weapons appear in wishes; skip 1/2-star starter weapons.
            if (weapon.Quality < Model.Intrinsic.QualityType.QUALITY_BLUE || string.IsNullOrWhiteSpace(weapon.Icon))
            {
                continue;
            }

            string fileName = $"{weapon.Icon}.png";
            Uri cacheUri = StaticResourcesEndpoints.StaticRaw("EquipIcon", fileName).ToUri();
            if (imageCache.TryGetExistingFile(cacheUri) is not { HasValue: true })
            {
                missing.TryAdd(weapon.Id, new("EquipIcon", fileName));
            }
        }

        return missing;
    }

    private async ValueTask<ImmutableArray<CalculateAvatar>> FetchOfficialAvatarsWithFallbackAsync(CalculateClient client, CancellationToken token)
    {
        try
        {
            ImmutableArray<CalculateAvatar> cn = await client.GetPublicAvatarListAsync(isOversea: false, token).ConfigureAwait(false);
            if (!cn.IsDefaultOrEmpty)
            {
                return cn;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "CN official avatar list failed; falling back to HoYoLAB");
        }

        try
        {
            return await client.GetPublicAvatarListAsync(isOversea: true, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "HoYoLAB official avatar list fallback failed");
            return [];
        }
    }

    private async ValueTask<ImmutableArray<CalculateWeapon>> FetchOfficialWeaponsWithFallbackAsync(CalculateClient client, CancellationToken token)
    {
        try
        {
            ImmutableArray<CalculateWeapon> cn = await client.GetPublicWeaponListAsync(isOversea: false, token).ConfigureAwait(false);
            if (!cn.IsDefaultOrEmpty)
            {
                return cn;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "CN official weapon list failed; falling back to HoYoLAB");
        }

        try
        {
            return await client.GetPublicWeaponListAsync(isOversea: true, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "HoYoLAB official weapon list fallback failed");
            return [];
        }
    }

    private async ValueTask<bool> TryDownloadAndStoreAsync(HttpClient httpClient, IconCacheTarget target, Uri officialUrl, CancellationToken token)
    {
        using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(PerImageTimeout);

        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(officialUrl, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            if (response.Content.Headers.ContentType?.MediaType is MediaTypeNames.Application.Json or MediaTypeNames.Text.Html)
            {
                return false;
            }

            byte[] bytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!OfficialWishIconValidator.IsValidIconPayload(bytes))
            {
                return false;
            }

            using MemoryStream stream = new(bytes, writable: false);
            await imageCache.StoreFileAsync(target.Category, target.FileName, stream, token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Failed downloading official wish icon {FileName}", target.FileName);
            return false;
        }
    }

    private readonly record struct IconCacheTarget(string Category, string FileName);
}
