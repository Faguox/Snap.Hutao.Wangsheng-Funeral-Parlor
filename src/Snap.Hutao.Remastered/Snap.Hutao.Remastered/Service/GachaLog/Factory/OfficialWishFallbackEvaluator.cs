// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

namespace Snap.Hutao.Remastered.Service.GachaLog.Factory;

/// <summary>
/// Pure fallback evaluator for 50/50 (IsUp) classification when a wish pull occurred after
/// the latest embedded GachaEvent schedule. Historical pulls covered by GachaEvent continue
/// to use exact banner UP lists; newer pulls classify standard-pool 5-stars (built-in roster
/// plus any 5-star observed in the user's own Standard wish history) as off-banner (false)
/// and event-exclusive 5-stars as featured UP (true).
/// </summary>
public static class OfficialWishFallbackEvaluator
{
    public const int StandardGachaType = 200;
    public const int ActivityAvatarGachaType = 301;
    public const int ActivityWeaponGachaType = 302;
    public const int SpecialActivityAvatarGachaType = 400;
    public const int ActivityCityGachaType = 500;

    public static bool IsStandardWishGachaType(int gachaType)
    {
        return gachaType == StandardGachaType;
    }

    public static bool ResolveFallbackAvatarIsUp(
        int gachaType,
        uint avatarId,
        bool isBuiltInStandardAvatar,
        IReadOnlySet<uint>? observedStandardAvatarIds)
    {
        if (gachaType is not (ActivityAvatarGachaType or SpecialActivityAvatarGachaType))
        {
            return false;
        }

        if (isBuiltInStandardAvatar)
        {
            return false;
        }

        return observedStandardAvatarIds is null || !observedStandardAvatarIds.Contains(avatarId);
    }

    public static bool ResolveFallbackWeaponIsUp(
        int gachaType,
        uint weaponId,
        bool isBuiltInStandardWeapon,
        IReadOnlySet<uint>? observedStandardWeaponIds)
    {
        if (gachaType != ActivityWeaponGachaType)
        {
            return false;
        }

        if (isBuiltInStandardWeapon)
        {
            return false;
        }

        return observedStandardWeaponIds is null || !observedStandardWeaponIds.Contains(weaponId);
    }
}
