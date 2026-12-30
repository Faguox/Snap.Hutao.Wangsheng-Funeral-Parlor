// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core.Caching;
using Snap.Hutao.Remastered.Service.Metadata;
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
    ValueTask<int> EnsureIconsCachedAsync(CancellationToken token = default);
}

/// <summary>
/// Automatically populates local ImageCache entries for wish character &amp; weapon icons
/// directly from official MiHoYo/HoYoLAB public calculator APIs (no login/cookie required,
/// no third-party servers). Existing cached files are skipped; partial downloads resume cleanly.
/// </summary>
[Service(ServiceLifetime.Singleton, typeof(IOfficialWishIconSyncService))]
public sealed partial class OfficialWishIconSyncService : IOfficialWishIconSyncService, IDisposable
{
    private const int MaxConcurrentDownloads = 4;
    private static readonly TimeSpan PerImageTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(10);

    private readonly IServiceProvider serviceProvider;
    private readonly IMetadataService metadataService;
    private readonly IImageCache imageCache;
    private readonly IHttpClientFactory httpClientFactory;
    private readonly ILogger<OfficialWishIconSyncService> logger;

    private readonly SemaphoreSlim syncGate = new(1, 1);
    private DateTimeOffset lastListFailureUtc = DateTimeOffset.MinValue;

    [GeneratedConstructor]
    public partial OfficialWishIconSyncService(IServiceProvider serviceProvider);

    public void Dispose()
    {
        syncGate.Dispose();
    }

    public async ValueTask<int> EnsureIconsCachedAsync(CancellationToken token = default)
    {
        await syncGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!metadataService.IsInitialized)
            {
                bool ok = await metadataService.InitializeOfflineAsync(token).ConfigureAwait(false);
                if (!ok)
                {
                    return 0;
                }
            }

            ImmutableArray<MetadataAvatar> avatars = await metadataService.FromCacheOrSourceAsync<MetadataAvatar>(MetadataCategories.Avatar, token).ConfigureAwait(false);
            ImmutableArray<MetadataWeapon> weapons = await metadataService.FromCacheOrSourceAsync<MetadataWeapon>(MetadataCategories.Weapon, token).ConfigureAwait(false);

            Dictionary<uint, IconCacheTarget> missingAvatars = CollectMissingAvatars(avatars);
            Dictionary<uint, IconCacheTarget> missingWeapons = CollectMissingWeapons(weapons);

            if (missingAvatars.Count == 0 && missingWeapons.Count == 0)
            {
                return 0;
            }

            if (DateTimeOffset.UtcNow - lastListFailureUtc < FailureBackoff)
            {
                return 0;
            }

            logger.LogInformation(
                "Official wish icon sync starting: {MissingAvatars} missing avatars, {MissingWeapons} missing weapons",
                missingAvatars.Count,
                missingWeapons.Count);

            List<(IconCacheTarget Target, Uri OfficialUrl)> downloadQueue = [];
            using (IServiceScope scope = serviceProvider.CreateScope())
            {
                CalculateClient calculateClient = scope.ServiceProvider.GetRequiredService<CalculateClient>();

                if (missingAvatars.Count > 0)
                {
                    ImmutableArray<CalculateAvatar> officialAvatars = await FetchOfficialAvatarsWithFallbackAsync(calculateClient, token).ConfigureAwait(false);
                    foreach (CalculateAvatar entry in officialAvatars)
                    {
                        if (missingAvatars.Remove(entry.Id, out IconCacheTarget target)
                            && OfficialWishIconValidator.IsAllowedOfficialIconUrl(entry.Icon))
                        {
                            downloadQueue.Add((target, entry.Icon));
                        }
                    }
                }

                if (missingWeapons.Count > 0)
                {
                    ImmutableArray<CalculateWeapon> officialWeapons = await FetchOfficialWeaponsWithFallbackAsync(calculateClient, token).ConfigureAwait(false);
                    foreach (CalculateWeapon entry in officialWeapons)
                    {
                        if (missingWeapons.Remove(entry.Id, out IconCacheTarget target)
                            && OfficialWishIconValidator.IsAllowedOfficialIconUrl(entry.Icon))
                        {
                            downloadQueue.Add((target, entry.Icon));
                        }
                    }
                }
            }

            if (downloadQueue.Count == 0)
            {
                lastListFailureUtc = DateTimeOffset.UtcNow;
                logger.LogWarning("Official wish icon sync received no matching official icon URLs; backing off for {Minutes}m", FailureBackoff.TotalMinutes);
                return 0;
            }

            int downloadedCount = 0;
            int failedCount = 0;

            using HttpClient httpClient = httpClientFactory.CreateClient();
            httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://webstatic.mihoyo.com/");

            ParallelOptions parallelOptions = new()
            {
                MaxDegreeOfParallelism = MaxConcurrentDownloads,
                CancellationToken = token,
            };

            await Parallel.ForEachAsync(downloadQueue, parallelOptions, async (item, ct) =>
            {
                bool saved = await TryDownloadAndStoreAsync(httpClient, item.Target, item.OfficialUrl, ct).ConfigureAwait(false);
                if (saved)
                {
                    Interlocked.Increment(ref downloadedCount);
                }
                else
                {
                    Interlocked.Increment(ref failedCount);
                }
            }).ConfigureAwait(false);

            if (downloadedCount == 0 && failedCount > 0)
            {
                lastListFailureUtc = DateTimeOffset.UtcNow;
            }

            logger.LogInformation(
                "Official wish icon sync completed: {Downloaded} saved, {Failed} failed (queued={Queued})",
                downloadedCount,
                failedCount,
                downloadQueue.Count);

            return downloadedCount;
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        catch (Exception ex)
        {
            lastListFailureUtc = DateTimeOffset.UtcNow;
            logger.LogWarning(ex, "Official wish icon sync encountered an error");
            return 0;
        }
        finally
        {
            syncGate.Release();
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
            if (imageCache.TryGetExistingFile(cacheUri) is null)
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
            if (imageCache.TryGetExistingFile(cacheUri) is null)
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
