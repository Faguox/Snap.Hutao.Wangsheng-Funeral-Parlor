// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core.IO;
using Snap.Hutao.Remastered.Service.GachaLog;
using System.Buffers.Binary;
using System.Text;

namespace Snap.Hutao.Remastered.Test.RuntimeBehavior;

[TestClass]
public sealed class OfficialWishIconValidatorTest
{
    [TestMethod]
    public void IsAllowedOfficialIconUrlAcceptsMiHoYoOfficialCdnsAndRejectsThirdParty()
    {
        Assert.IsTrue(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://act-webstatic.mihoyo.com/hk4e/e20200928calculate/item_icon/6a0cf98d/233e3baf9bd2c030a49b46c31173da9e.png")));
        Assert.IsTrue(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://uploadstatic.mihoyo.com/hk4e/e20200928calculate/common/sample.png")));
        Assert.IsTrue(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://fastcdn.mihoyo.com/static-resource-v2/2025/01/01/icon.webp")));
        Assert.IsTrue(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://act-webstatic.hoyoverse.com/hk4e/e20200928calculate/item_icon/abc/def.png")));

        Assert.IsFalse(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("http://act-webstatic.mihoyo.com/hk4e/e20200928calculate/item_icon/a/b.png")));
        Assert.IsFalse(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://api.snaphutaorp.org/static/raw/AvatarIcon/UI_AvatarIcon_Ayaka.png")));
        Assert.IsFalse(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://evil.example.com/act-webstatic.mihoyo.com/icon.png")));
        Assert.IsFalse(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://act-webstatic.mihoyo.com/hk4e/icon.png?x-oss-process=1")));
        Assert.IsFalse(OfficialWishIconValidator.IsAllowedOfficialIconUrl(new("https://act-webstatic.mihoyo.com/hk4e/icon.html")));
    }

    [TestMethod]
    public void IsValidIconPayloadValidatesPngDimensionsAndWebPAndRejectsHtml()
    {
        byte[] validPng = CreateSyntheticPngHeader(256, 256);
        Assert.IsTrue(OfficialWishIconValidator.IsValidIconPayload(validPng));

        byte[] tinyPng = CreateSyntheticPngHeader(16, 16);
        Assert.IsFalse(OfficialWishIconValidator.IsValidIconPayload(tinyPng));

        byte[] validWebP = new byte[64];
        "RIFF"u8.CopyTo(validWebP.AsSpan(0, 4));
        "WEBP"u8.CopyTo(validWebP.AsSpan(8, 4));
        Assert.IsTrue(OfficialWishIconValidator.IsValidIconPayload(validWebP));

        byte[] html = Encoding.UTF8.GetBytes("<html><body>404 Not Found - not an icon image</body></html>");
        Assert.IsFalse(OfficialWishIconValidator.IsValidIconPayload(html));
        Assert.IsFalse(OfficialWishIconValidator.IsValidIconPayload([]));
    }

    [TestMethod]
    public void IsBlockedUpstreamStaticHostBlocksThirdPartyMirrorsOnly()
    {
        Assert.IsTrue(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://api.snaphutaorp.org/static/raw/AvatarIcon/UI_AvatarIcon_Ayaka.png")));
        Assert.IsTrue(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://static.snaphutaorp.org/raw/test.png")));
        Assert.IsTrue(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://snaphutaorp.org/test.png")));
        Assert.IsTrue(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://api.hutaorp.org/static/raw/EquipIcon/UI_EquipIcon_Sword_Narukami.png")));
        Assert.IsTrue(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://hutaorp.org/test.png")));

        Assert.IsFalse(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://upload-bbs.mihoyo.com/upload/2020/09/15/banner.png")));
        Assert.IsFalse(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://act-webstatic.mihoyo.com/hk4e/e20200928calculate/item_icon/a/b.png")));
        Assert.IsFalse(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(new("https://not-hutaorp.org/icon.png")));
        Assert.IsFalse(OfficialWishIconValidator.IsBlockedUpstreamStaticHost(null));
    }

    [TestMethod]
    public void ValueFileNullablePatternHandlesImplicitNullConversion()
    {
        // Regression test: `cond ? valueFile : null` implicitly converts `null` via ValueFile(string?)
        // producing a non-null Nullable<ValueFile> whose Value.HasValue is false.
        ValueFile? explicitNull = ReturnExplicitNull();
        Assert.IsTrue(explicitNull is null);
        Assert.IsTrue(explicitNull is not { HasValue: true });

        ValueFile? wrappedEmpty = (ValueFile)(string?)null;
        Assert.IsFalse(wrappedEmpty is null);
        Assert.IsTrue(wrappedEmpty is not { HasValue: true });

        ValueFile? validFile = (ValueFile)"C:\\cache\\icon";
        Assert.IsTrue(validFile is { HasValue: true });

        static ValueFile? ReturnExplicitNull()
        {
            return null;
        }
    }

    private static byte[] CreateSyntheticPngHeader(uint width, uint height)
    {
        byte[] data = new byte[64];
        byte[] signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(data, 0);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8, 4), 13);
        "IHDR"u8.CopyTo(data.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16, 4), width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20, 4), height);
        return data;
    }
}
