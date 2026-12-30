// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using System.Globalization;
using System.IO;

namespace Snap.Hutao.Remastered.Service.Metadata.Provider.Embedded;

/// <summary>
/// Local persistent overlay of newly released avatars and weapons discovered directly from
/// official MiHoYo / HoYoLAB public calculator APIs. Merged on top of the embedded offline
/// metadata archive so newly released wish items resolve names, rarities, elements, and icons
/// even before the user installs a newer release.
/// </summary>
public sealed class OfficialMetadataOverlayDocument
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public List<OfficialOverlayAvatarEntry> Avatars { get; set; } = [];

    public List<OfficialOverlayWeaponEntry> Weapons { get; set; } = [];
}

public sealed class OfficialOverlayAvatarEntry
{
    public uint Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int Quality { get; set; }

    public int WeaponType { get; set; }

    public int ElementAttrId { get; set; }

    public string Icon { get; set; } = string.Empty;
}

public sealed class OfficialOverlayWeaponEntry
{
    public uint Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public int RankLevel { get; set; }

    public int WeaponType { get; set; }

    public string Icon { get; set; } = string.Empty;
}

public readonly record struct OfficialMetadataOverlayMergeResult(
    OfficialMetadataOverlayDocument Document,
    int AddedAvatars,
    int AddedWeapons,
    int PrunedEntries)
{
    public bool HasCatalogChanges => AddedAvatars > 0 || AddedWeapons > 0 || PrunedEntries > 0;
}

public static class OfficialMetadataOverlayStore
{
    public static string BuildSyntheticAvatarIconName(uint avatarId)
    {
        return string.Create(CultureInfo.InvariantCulture, $"UI_AvatarIcon_Id_{avatarId}");
    }

    public static string BuildSyntheticWeaponIconName(uint weaponId)
    {
        return string.Create(CultureInfo.InvariantCulture, $"UI_EquipIcon_Id_{weaponId}");
    }

    public static bool IsMasterAvatarId(uint avatarId)
    {
        // PlayerBoy, PlayerGirl, MannequinBoy, MannequinGirl — injected separately by AvatarIds.WithPlayers.
        return avatarId is 10000005U or 10000007U or 10000117U or 10000118U;
    }

    public static bool IsValidIconKey(string? icon)
    {
        if (string.IsNullOrWhiteSpace(icon))
        {
            return false;
        }

        foreach (char c in icon)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsRefreshDue(OfficialMetadataOverlayDocument? document, DateTimeOffset nowUtc, TimeSpan refreshInterval)
    {
        if (document is null || document.UpdatedAtUtc == default)
        {
            return true;
        }

        return nowUtc - document.UpdatedAtUtc >= refreshInterval;
    }

    public static OfficialMetadataOverlayDocument TryLoad(string filePath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return new();
            }

            byte[] bytes = File.ReadAllBytes(filePath);
            if (bytes.Length == 0)
            {
                return new();
            }

            OfficialMetadataOverlayDocument? document = JsonSerializer.Deserialize(bytes, OfficialMetadataOverlayJsonContext.Default.OfficialMetadataOverlayDocument);
            if (document is null || document.SchemaVersion != OfficialMetadataOverlayDocument.CurrentSchemaVersion)
            {
                return new();
            }

            document.Avatars ??= [];
            document.Weapons ??= [];
            return document;
        }
        catch
        {
            return new();
        }
    }

    public static void SaveAtomic(string filePath, OfficialMetadataOverlayDocument document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(document);

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        document.SchemaVersion = OfficialMetadataOverlayDocument.CurrentSchemaVersion;
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(document, OfficialMetadataOverlayJsonContext.Default.OfficialMetadataOverlayDocument);
        string tempPath = $"{filePath}.{Environment.ProcessId}.tmp";

        try
        {
            File.WriteAllBytes(tempPath, payload);
            File.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Ignore cleanup failure after write error.
            }

            throw;
        }
    }

    public static OfficialMetadataOverlayMergeResult MergeDiscoveredItems(
        OfficialMetadataOverlayDocument? existing,
        IReadOnlySet<uint> embeddedAvatarIds,
        IReadOnlySet<string> embeddedAvatarNames,
        IEnumerable<OfficialOverlayAvatarEntry> discoveredAvatars,
        IReadOnlySet<uint> embeddedWeaponIds,
        IReadOnlySet<string> embeddedWeaponNames,
        IEnumerable<OfficialOverlayWeaponEntry> discoveredWeapons,
        DateTimeOffset nowUtc)
    {
        List<OfficialOverlayAvatarEntry> mergedAvatars = [];
        HashSet<uint> seenAvatarIds = [.. embeddedAvatarIds];
        HashSet<string> seenAvatarNames = new(embeddedAvatarNames, StringComparer.Ordinal);
        int pruned = 0;

        if (existing?.Avatars is { Count: > 0 } existingAvatars)
        {
            foreach (OfficialOverlayAvatarEntry entry in existingAvatars)
            {
                if (TryNormalizeAvatar(entry, seenAvatarIds, seenAvatarNames, out OfficialOverlayAvatarEntry? normalized))
                {
                    mergedAvatars.Add(normalized);
                }
                else
                {
                    pruned++;
                }
            }
        }

        int addedAvatars = 0;
        foreach (OfficialOverlayAvatarEntry entry in discoveredAvatars)
        {
            if (TryNormalizeAvatar(entry, seenAvatarIds, seenAvatarNames, out OfficialOverlayAvatarEntry? normalized))
            {
                mergedAvatars.Add(normalized);
                addedAvatars++;
            }
        }

        List<OfficialOverlayWeaponEntry> mergedWeapons = [];
        HashSet<uint> seenWeaponIds = [.. embeddedWeaponIds];
        HashSet<string> seenWeaponNames = new(embeddedWeaponNames, StringComparer.Ordinal);

        if (existing?.Weapons is { Count: > 0 } existingWeapons)
        {
            foreach (OfficialOverlayWeaponEntry entry in existingWeapons)
            {
                if (TryNormalizeWeapon(entry, seenWeaponIds, seenWeaponNames, out OfficialOverlayWeaponEntry? normalized))
                {
                    mergedWeapons.Add(normalized);
                }
                else
                {
                    pruned++;
                }
            }
        }

        int addedWeapons = 0;
        foreach (OfficialOverlayWeaponEntry entry in discoveredWeapons)
        {
            if (TryNormalizeWeapon(entry, seenWeaponIds, seenWeaponNames, out OfficialOverlayWeaponEntry? normalized))
            {
                mergedWeapons.Add(normalized);
                addedWeapons++;
            }
        }

        mergedAvatars.Sort(static (left, right) => left.Id.CompareTo(right.Id));
        mergedWeapons.Sort(static (left, right) => left.Id.CompareTo(right.Id));

        OfficialMetadataOverlayDocument resultDoc = new()
        {
            SchemaVersion = OfficialMetadataOverlayDocument.CurrentSchemaVersion,
            UpdatedAtUtc = nowUtc,
            Avatars = mergedAvatars,
            Weapons = mergedWeapons,
        };

        return new(resultDoc, addedAvatars, addedWeapons, pruned);
    }

    private static bool TryNormalizeAvatar(
        OfficialOverlayAvatarEntry entry,
        HashSet<uint> seenIds,
        HashSet<string> seenNames,
        [NotNullWhen(true)] out OfficialOverlayAvatarEntry? normalized)
    {
        normalized = null;
        if (entry.Id is < 10_000_000U or > 99_999_999U || IsMasterAvatarId(entry.Id))
        {
            return false;
        }

        if (entry.Quality is not (4 or 5))
        {
            return false;
        }

        if (!IsValidWeaponType(entry.WeaponType) || entry.ElementAttrId is < 1 or > 7)
        {
            return false;
        }

        string name = entry.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (seenIds.Contains(entry.Id) || seenNames.Contains(name))
        {
            return false;
        }

        seenIds.Add(entry.Id);
        seenNames.Add(name);

        normalized = new()
        {
            Id = entry.Id,
            Name = name,
            Quality = entry.Quality,
            WeaponType = entry.WeaponType,
            ElementAttrId = entry.ElementAttrId,
            Icon = IsValidIconKey(entry.Icon) ? entry.Icon : BuildSyntheticAvatarIconName(entry.Id),
        };
        return true;
    }

    private static bool TryNormalizeWeapon(
        OfficialOverlayWeaponEntry entry,
        HashSet<uint> seenIds,
        HashSet<string> seenNames,
        [NotNullWhen(true)] out OfficialOverlayWeaponEntry? normalized)
    {
        normalized = null;
        if (entry.Id is < 10_000U or > 99_999U)
        {
            return false;
        }

        if (entry.RankLevel is not (3 or 4 or 5))
        {
            return false;
        }

        if (!IsValidWeaponType(entry.WeaponType))
        {
            return false;
        }

        string name = entry.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (seenIds.Contains(entry.Id) || seenNames.Contains(name))
        {
            return false;
        }

        seenIds.Add(entry.Id);
        seenNames.Add(name);

        normalized = new()
        {
            Id = entry.Id,
            Name = name,
            RankLevel = entry.RankLevel,
            WeaponType = entry.WeaponType,
            Icon = IsValidIconKey(entry.Icon) ? entry.Icon : BuildSyntheticWeaponIconName(entry.Id),
        };
        return true;
    }

    private static bool IsValidWeaponType(int weaponType)
    {
        return weaponType is 1 or 10 or 11 or 12 or 13;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(OfficialMetadataOverlayDocument))]
internal sealed partial class OfficialMetadataOverlayJsonContext : JsonSerializerContext;
