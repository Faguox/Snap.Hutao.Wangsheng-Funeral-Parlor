// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core.Caching;
using Snap.Hutao.Remastered.Service.GachaLog.Factory;
using Snap.Hutao.Remastered.Service.Metadata.Provider.Embedded;
using System.IO;
using System.IO.Compression;

namespace Snap.Hutao.Remastered.Test.RuntimeBehavior;

[TestClass]
public sealed class OfficialWishSelfEvolutionTest
{
    [TestMethod]
    public void SyntheticIconKeysSatisfyImageResourceBundleContract()
    {
        string avatarIcon = OfficialMetadataOverlayStore.BuildSyntheticAvatarIconName(10000199U);
        string weaponIcon = OfficialMetadataOverlayStore.BuildSyntheticWeaponIconName(15599U);

        Assert.AreEqual("UI_AvatarIcon_Id_10000199", avatarIcon);
        Assert.AreEqual("UI_EquipIcon_Id_15599", weaponIcon);
        Assert.IsTrue(OfficialMetadataOverlayStore.IsValidIconKey(avatarIcon));
        Assert.IsTrue(OfficialMetadataOverlayStore.IsValidIconKey(weaponIcon));
        Assert.IsTrue(ImageResourceBundle.IsResourcePath($"AvatarIcon/{avatarIcon}.png"));
        Assert.IsTrue(ImageResourceBundle.IsResourcePath($"EquipIcon/{weaponIcon}.png"));

        Assert.IsFalse(OfficialMetadataOverlayStore.IsValidIconKey("../evil"));
        Assert.IsFalse(OfficialMetadataOverlayStore.IsValidIconKey("AvatarIcon/foo.png"));
        Assert.IsFalse(OfficialMetadataOverlayStore.IsValidIconKey(""));
    }

    [TestMethod]
    public void OverlayMergeAddsNewItemsSkipsMastersAndPrunesGraduatedEntries()
    {
        DateTimeOffset now = new(2027, 1, 28, 12, 0, 0, TimeSpan.Zero);

        OfficialMetadataOverlayDocument existing = new()
        {
            UpdatedAtUtc = now.AddDays(-2),
            Avatars =
            [
                new() { Id = 10000150U, Name = "奥黛塔", Quality = 5, WeaponType = 1, ElementAttrId = 7, Icon = "UI_AvatarIcon_Id_10000150" },
                new() { Id = 10000198U, Name = "保留角色", Quality = 4, WeaponType = 10, ElementAttrId = 6, Icon = "UI_AvatarIcon_Id_10000198" },
            ],
            Weapons =
            [
                new() { Id = 15517U, Name = "银昼", RankLevel = 5, WeaponType = 12, Icon = "UI_EquipIcon_Id_15517" },
            ],
        };

        HashSet<uint> embeddedAvatarIds = [10000150U];
        HashSet<string> embeddedAvatarNames = new(["奥黛塔"], StringComparer.Ordinal);
        HashSet<uint> embeddedWeaponIds = [15517U];
        HashSet<string> embeddedWeaponNames = new(["银昼"], StringComparer.Ordinal);

        OfficialOverlayAvatarEntry[] discoveredAvatars =
        [
            new() { Id = 10000005U, Name = "旅行者", Quality = 5, WeaponType = 1, ElementAttrId = 7, Icon = "" },
            new() { Id = 10000117U, Name = "奇偶·男性", Quality = 5, WeaponType = 1, ElementAttrId = 7, Icon = "" },
            new() { Id = 10000199U, Name = "新五星角色", Quality = 5, WeaponType = 12, ElementAttrId = 7, Icon = "" },
            new() { Id = 10000200U, Name = "奥黛塔", Quality = 5, WeaponType = 1, ElementAttrId = 7, Icon = "" }, // Duplicate name collision
            new() { Id = 10000201U, Name = "坏星级", Quality = 3, WeaponType = 1, ElementAttrId = 7, Icon = "" }, // Invalid avatar quality
        ];

        OfficialOverlayWeaponEntry[] discoveredWeapons =
        [
            new() { Id = 15599U, Name = "新五星弓", RankLevel = 5, WeaponType = 12, Icon = "../bad" },
            new() { Id = 15101U, Name = "一星武器", RankLevel = 1, WeaponType = 12, Icon = "" }, // Ignored non-wish rarity
        ];

        OfficialMetadataOverlayMergeResult result = OfficialMetadataOverlayStore.MergeDiscoveredItems(
            existing,
            embeddedAvatarIds,
            embeddedAvatarNames,
            discoveredAvatars,
            embeddedWeaponIds,
            embeddedWeaponNames,
            discoveredWeapons,
            now);

        Assert.IsTrue(result.HasCatalogChanges);
        Assert.AreEqual(1, result.AddedAvatars);
        Assert.AreEqual(1, result.AddedWeapons);
        Assert.AreEqual(2, result.PrunedEntries); // 10000150 & 15517 graduated into embedded

        Assert.AreEqual(2, result.Document.Avatars.Count);
        Assert.AreEqual(10000198U, result.Document.Avatars[0].Id);
        Assert.AreEqual(10000199U, result.Document.Avatars[1].Id);
        Assert.AreEqual("UI_AvatarIcon_Id_10000199", result.Document.Avatars[1].Icon);

        Assert.AreEqual(1, result.Document.Weapons.Count);
        Assert.AreEqual(15599U, result.Document.Weapons[0].Id);
        Assert.AreEqual("UI_EquipIcon_Id_15599", result.Document.Weapons[0].Icon);
        Assert.AreEqual(now, result.Document.UpdatedAtUtc);
    }

    [TestMethod]
    public void OverlayAtomicSaveLoadAndCorruptionFallbackWork()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hutao-overlay-test-{Guid.NewGuid():N}");
        try
        {
            string overlayPath = Path.Combine(tempDir, "catalog_overlay.json");
            Assert.IsTrue(OfficialMetadataOverlayStore.IsRefreshDue(OfficialMetadataOverlayStore.TryLoad(overlayPath), DateTimeOffset.UtcNow, TimeSpan.FromHours(24)));

            DateTimeOffset stamp = new(2027, 2, 1, 8, 30, 0, TimeSpan.Zero);
            OfficialMetadataOverlayDocument doc = new()
            {
                UpdatedAtUtc = stamp,
                Avatars = [new() { Id = 10000199U, Name = "测试角色", Quality = 5, WeaponType = 1, ElementAttrId = 1, Icon = "UI_AvatarIcon_Id_10000199" }],
                Weapons = [new() { Id = 11599U, Name = "测试单手剑", RankLevel = 5, WeaponType = 1, Icon = "UI_EquipIcon_Id_11599" }],
            };

            OfficialMetadataOverlayStore.SaveAtomic(overlayPath, doc);
            OfficialMetadataOverlayDocument loaded = OfficialMetadataOverlayStore.TryLoad(overlayPath);

            Assert.AreEqual(stamp, loaded.UpdatedAtUtc);
            Assert.AreEqual(1, loaded.Avatars.Count);
            Assert.AreEqual("测试角色", loaded.Avatars[0].Name);
            Assert.AreEqual(1, loaded.Weapons.Count);
            Assert.AreEqual("测试单手剑", loaded.Weapons[0].Name);
            Assert.IsFalse(OfficialMetadataOverlayStore.IsRefreshDue(loaded, stamp.AddHours(12), TimeSpan.FromHours(24)));
            Assert.IsTrue(OfficialMetadataOverlayStore.IsRefreshDue(loaded, stamp.AddHours(24), TimeSpan.FromHours(24)));

            // Corrupt file degrades gracefully to empty document instead of throwing.
            File.WriteAllText(overlayPath, "{ not valid json");
            OfficialMetadataOverlayDocument corruptFallback = OfficialMetadataOverlayStore.TryLoad(overlayPath);
            Assert.AreEqual(0, corruptFallback.Avatars.Count);
            Assert.AreEqual(0, corruptFallback.Weapons.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void FallbackEvaluatorDistinguishesLimitedBuiltInStandardAndObservedStandard()
    {
        HashSet<uint> observedStandardAvatars = [10000190U];
        HashSet<uint> observedStandardWeapons = [15590U];

        // Character Event Wish (301 / 400)
        Assert.IsTrue(OfficialWishFallbackEvaluator.ResolveFallbackAvatarIsUp(301, 10000199U, isBuiltInStandardAvatar: false, observedStandardAvatars));
        Assert.IsTrue(OfficialWishFallbackEvaluator.ResolveFallbackAvatarIsUp(400, 10000199U, isBuiltInStandardAvatar: false, observedStandardAvatars));
        Assert.IsFalse(OfficialWishFallbackEvaluator.ResolveFallbackAvatarIsUp(301, 10000016U, isBuiltInStandardAvatar: true, observedStandardAvatars));
        Assert.IsFalse(OfficialWishFallbackEvaluator.ResolveFallbackAvatarIsUp(301, 10000190U, isBuiltInStandardAvatar: false, observedStandardAvatars));

        // Standard (200), Novice (100), Chronicled (500) never guess IsUp in fallback mode
        Assert.IsFalse(OfficialWishFallbackEvaluator.ResolveFallbackAvatarIsUp(200, 10000199U, isBuiltInStandardAvatar: false, observedStandardAvatars));
        Assert.IsFalse(OfficialWishFallbackEvaluator.ResolveFallbackAvatarIsUp(500, 10000199U, isBuiltInStandardAvatar: false, observedStandardAvatars));

        // Weapon Event Wish (302)
        Assert.IsTrue(OfficialWishFallbackEvaluator.ResolveFallbackWeaponIsUp(302, 15599U, isBuiltInStandardWeapon: false, observedStandardWeapons));
        Assert.IsFalse(OfficialWishFallbackEvaluator.ResolveFallbackWeaponIsUp(302, 15501U, isBuiltInStandardWeapon: true, observedStandardWeapons));
        Assert.IsFalse(OfficialWishFallbackEvaluator.ResolveFallbackWeaponIsUp(302, 15590U, isBuiltInStandardWeapon: false, observedStandardWeapons));
        Assert.IsFalse(OfficialWishFallbackEvaluator.ResolveFallbackWeaponIsUp(200, 15599U, isBuiltInStandardWeapon: false, observedStandardWeapons));
    }

    [TestMethod]
    public void BundledWishMetadataArchivesSatisfyRuntimeContracts()
    {
        string? embeddedDir = FindEmbeddedMetadataDirectory();
        Assert.IsNotNull(embeddedDir, "Could not locate embedded WishMetadata directory from test execution path.");

        foreach (string zipName in new[] { "WishMetadata_CHS.zip", "WishMetadata_EN.zip" })
        {
            string zipPath = Path.Combine(embeddedDir, zipName);
            Assert.IsTrue(File.Exists(zipPath), $"Missing {zipPath}");

            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            HashSet<uint> avatarIds = [];
            HashSet<string> avatarNames = new(StringComparer.Ordinal);
            using (Stream avatarStream = archive.GetEntry("Avatar.json")!.Open())
            using (JsonDocument doc = JsonDocument.Parse(avatarStream))
            {
                Assert.IsTrue(doc.RootElement.GetArrayLength() >= 120, $"{zipName} Avatar.json unexpectedly small");
                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    uint id = item.GetProperty("Id").GetUInt32();
                    string name = item.GetProperty("Name").GetString() ?? string.Empty;
                    string icon = item.GetProperty("Icon").GetString() ?? string.Empty;
                    Assert.IsFalse(OfficialMetadataOverlayStore.IsMasterAvatarId(id), $"{zipName} must not contain master avatar {id}");
                    Assert.IsTrue(avatarIds.Add(id), $"{zipName} duplicate Avatar Id {id}");
                    Assert.IsFalse(string.IsNullOrWhiteSpace(name), $"{zipName} empty Avatar Name for {id}");
                    Assert.IsTrue(avatarNames.Add(name), $"{zipName} duplicate Avatar Name {name}");
                    Assert.IsTrue(ImageResourceBundle.IsResourcePath($"AvatarIcon/{icon}.png"), $"{zipName} invalid Avatar Icon {icon}");
                }
            }

            HashSet<uint> weaponIds = [];
            HashSet<string> weaponNames = new(StringComparer.Ordinal);
            using (Stream weaponStream = archive.GetEntry("Weapon.json")!.Open())
            using (JsonDocument doc = JsonDocument.Parse(weaponStream))
            {
                Assert.IsTrue(doc.RootElement.GetArrayLength() >= 240, $"{zipName} Weapon.json unexpectedly small");
                foreach (JsonElement item in doc.RootElement.EnumerateArray())
                {
                    uint id = item.GetProperty("Id").GetUInt32();
                    string name = item.GetProperty("Name").GetString() ?? string.Empty;
                    string icon = item.GetProperty("Icon").GetString() ?? string.Empty;
                    Assert.IsTrue(weaponIds.Add(id), $"{zipName} duplicate Weapon Id {id}");
                    Assert.IsFalse(string.IsNullOrWhiteSpace(name), $"{zipName} empty Weapon Name for {id}");
                    Assert.IsTrue(weaponNames.Add(name), $"{zipName} duplicate Weapon Name {name}");
                    Assert.IsTrue(ImageResourceBundle.IsResourcePath($"EquipIcon/{icon}.png"), $"{zipName} invalid Weapon Icon {icon}");
                }
            }

            using (Stream eventStream = archive.GetEntry("GachaEvent.json")!.Open())
            using (JsonDocument doc = JsonDocument.Parse(eventStream))
            {
                Assert.IsTrue(doc.RootElement.GetArrayLength() >= 300, $"{zipName} GachaEvent.json unexpectedly small");
                foreach (JsonElement ev in doc.RootElement.EnumerateArray())
                {
                    DateTimeOffset from = ev.GetProperty("From").GetDateTimeOffset();
                    DateTimeOffset to = ev.GetProperty("To").GetDateTimeOffset();
                    Assert.IsTrue(from < to, $"{zipName} GachaEvent has From >= To");

                    JsonElement upOrange = ev.GetProperty("UpOrangeList");
                    Assert.IsTrue(upOrange.GetArrayLength() >= 1, $"{zipName} GachaEvent has empty UpOrangeList");
                    foreach (JsonElement upIdElement in upOrange.EnumerateArray())
                    {
                        uint upId = upIdElement.GetUInt32();
                        Assert.IsTrue(avatarIds.Contains(upId) || weaponIds.Contains(upId), $"{zipName} unknown UpOrangeList id {upId}");
                    }
                }
            }
        }
    }

    private static string? FindEmbeddedMetadataDirectory()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            string candidate = Path.Combine(
                current.FullName,
                "src",
                "Snap.Hutao.Remastered",
                "Snap.Hutao.Remastered",
                "Service",
                "Metadata",
                "Provider",
                "Embedded");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return null;
    }
}
