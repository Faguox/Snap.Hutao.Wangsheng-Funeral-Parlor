// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Snap.Hutao.Remastered.Service.GachaLog;

/// <summary>
/// Pure validation helpers for official MiHoYo / HoYoverse static icon URLs and image payloads.
/// Zero WinUI dependencies so they can be unit-tested directly.
/// </summary>
public static class OfficialWishIconValidator
{
    private const int MinImageBytes = 33;
    private const int MaxImageBytes = 8 * 1024 * 1024;
    private const uint MinDimension = 32;
    private const uint MaxDimension = 4096;

    // Known legacy game_record placeholder returned with HTTP 200 for guessed avatar URLs.
    private const string KnownPlaceholderSha256 = "AE5D4D9BE2E3EE89C0FC94A326AAEFD8412C55D916BEF6F7D28C88EBF771AF7B";

    private static readonly string[] AllowedHosts =
    [
        "act-webstatic.mihoyo.com",
        "uploadstatic.mihoyo.com",
        "fastcdn.mihoyo.com",
        "upload-bbs.mihoyo.com",
        "act-webstatic.hoyoverse.com",
        "uploadstatic-sea.hoyoverse.com",
        "fastcdn.hoyoverse.com",
        "upload-os-bbs.hoyolab.com",
    ];

    public static bool IsAllowedOfficialIconUrl(Uri? uri)
    {
        if (uri is null
            || !uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || uri.Port != 443
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        bool hostAllowed = false;
        foreach (string allowed in AllowedHosts)
        {
            if (string.Equals(uri.Host, allowed, StringComparison.OrdinalIgnoreCase))
            {
                hostAllowed = true;
                break;
            }
        }

        if (!hostAllowed)
        {
            return false;
        }

        string path = uri.AbsolutePath;
        return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBlockedUpstreamStaticHost(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
        {
            return false;
        }

        string host = uri.Host;
        return host.Equals("snaphutaorp.org", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".snaphutaorp.org", StringComparison.OrdinalIgnoreCase)
            || host.Equals("hutaorp.org", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".hutaorp.org", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsValidIconPayload(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < MinImageBytes || bytes.Length > MaxImageBytes)
        {
            return false;
        }

        if (IsValidPng(bytes))
        {
            return !IsKnownPlaceholder(bytes);
        }

        if (IsValidWebP(bytes))
        {
            return !IsKnownPlaceholder(bytes);
        }

        return false;
    }

    private static bool IsValidPng(ReadOnlySpan<byte> bytes)
    {
        // 8-byte PNG signature + 4-byte IHDR length + "IHDR" + 4-byte width + 4-byte height = 24 bytes
        if (bytes.Length < 24)
        {
            return false;
        }

        ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
        if (!bytes[..8].SequenceEqual(signature))
        {
            return false;
        }

        if (!bytes.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return false;
        }

        uint width = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(20, 4));
        return width >= MinDimension && height >= MinDimension && width <= MaxDimension && height <= MaxDimension;
    }

    private static bool IsValidWebP(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 12)
        {
            return false;
        }

        return bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8);
    }

    private static bool IsKnownPlaceholder(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return string.Equals(Convert.ToHexString(hash), KnownPlaceholderSha256, StringComparison.OrdinalIgnoreCase);
    }
}
