// Copyright (c) DGP Studio. All rights reserved.
// Licensed under the MIT license.

using Snap.Hutao.Remastered.Core.Setting;
using Snap.Hutao.Remastered.UI.Windowing;

namespace Snap.Hutao.Remastered.Test.RuntimeBehavior;

[TestClass]
public sealed class WindowPlacementHelperTest
{
    [TestMethod]
    public void CalculateCenteredBoundsAlignsGeometricCenterOnPrimaryDisplay()
    {
        (int x, int y, int width, int height) = WindowPlacementHelper.CalculateCenteredBounds(
            outerX: 0,
            outerY: 0,
            outerWidth: 1920,
            outerHeight: 1080,
            workX: 0,
            workY: 0,
            workWidth: 1920,
            workHeight: 1032,
            desiredWidth: 1200,
            desiredHeight: 740);

        Assert.AreEqual(1200, width);
        Assert.AreEqual(740, height);
        Assert.AreEqual(360, x);
        Assert.AreEqual(170, y);
        Assert.AreEqual(960, x + (width / 2));
        Assert.AreEqual(540, y + (height / 2));
    }

    [TestMethod]
    public void CalculateCenteredBoundsHandlesNegativeCoordinateSecondaryDisplay()
    {
        (int x, int y, int width, int height) = WindowPlacementHelper.CalculateCenteredBounds(
            outerX: -2560,
            outerY: 0,
            outerWidth: 2560,
            outerHeight: 1440,
            workX: -2560,
            workY: 0,
            workWidth: 2560,
            workHeight: 1392,
            desiredWidth: 1200,
            desiredHeight: 740);

        Assert.AreEqual(-1880, x);
        Assert.AreEqual(350, y);
        Assert.AreEqual(-1280, x + (width / 2));
        Assert.AreEqual(720, y + (height / 2));
    }

    [TestMethod]
    public void CalculateCenteredBoundsClampsInsideWorkAreaWhenWindowExceedsSmallDisplay()
    {
        (int x, int y, int width, int height) = WindowPlacementHelper.CalculateCenteredBounds(
            outerX: 0,
            outerY: 0,
            outerWidth: 1366,
            outerHeight: 768,
            workX: 0,
            workY: 0,
            workWidth: 1366,
            workHeight: 720,
            desiredWidth: 1200,
            desiredHeight: 741);

        Assert.AreEqual(1200, width);
        Assert.AreEqual(720, height);
        Assert.AreEqual(83, x);
        Assert.AreEqual(0, y);
    }

    [TestMethod]
    public void CalculateRestoredBoundsPreservesSavedCornerPositionAndSize()
    {
        (int x, int y, int width, int height) = WindowPlacementHelper.CalculateRestoredBounds(
            workX: 0,
            workY: 0,
            workWidth: 1920,
            workHeight: 1032,
            savedX: 1080,
            savedY: 48,
            savedWidth: 800,
            savedHeight: 600);

        Assert.AreEqual(1080, x);
        Assert.AreEqual(48, y);
        Assert.AreEqual(800, width);
        Assert.AreEqual(600, height);
    }

    [TestMethod]
    public void CalculateRestoredBoundsClampsOffScreenPositionAfterMonitorChange()
    {
        (int x, int y, int width, int height) = WindowPlacementHelper.CalculateRestoredBounds(
            workX: 0,
            workY: 0,
            workWidth: 1920,
            workHeight: 1032,
            savedX: 2500,
            savedY: 900,
            savedWidth: 800,
            savedHeight: 600);

        Assert.AreEqual(1120, x);
        Assert.AreEqual(432, y);
        Assert.AreEqual(800, width);
        Assert.AreEqual(600, height);
    }

    [TestMethod]
    public void CalculateRestoredBoundsSupportsNegativeCoordinateSecondaryMonitor()
    {
        (int x, int y, int width, int height) = WindowPlacementHelper.CalculateRestoredBounds(
            workX: -2560,
            workY: 0,
            workWidth: 2560,
            workHeight: 1392,
            savedX: -900,
            savedY: 120,
            savedWidth: 800,
            savedHeight: 600);

        Assert.AreEqual(-900, x);
        Assert.AreEqual(120, y);
        Assert.AreEqual(800, width);
        Assert.AreEqual(600, height);
    }

    [TestMethod]
    public void LocalSettingsJsonReadsPersistedRectPointAndSizeDictionaries()
    {
        const string settingsJson = """
            {
              "Snap::Hutao::UI::Windowing::Placement::CompactWebView2Window": {
                "X": 1080,
                "Y": 48.5,
                "Width": 800,
                "Height": 600
              },
              "SamplePoint": { "X": -120, "Y": 64 },
              "SampleSize": { "Width": 640, "Height": 480 },
              "InvalidRect": { "X": 10, "Y": 20, "Width": -5, "Height": 100 }
            }
            """;

        Dictionary<string, object?> deserialized = LocalSettingsJson.Deserialize(settingsJson);

        Assert.IsInstanceOfType<IReadOnlyDictionary<string, object?>>(deserialized["Snap::Hutao::UI::Windowing::Placement::CompactWebView2Window"]);
        IReadOnlyDictionary<string, object?> rectDict = (IReadOnlyDictionary<string, object?>)deserialized["Snap::Hutao::UI::Windowing::Placement::CompactWebView2Window"]!;
        Assert.IsTrue(LocalSettingsJson.TryReadRectValues(rectDict, out double rx, out double ry, out double rw, out double rh));
        Assert.AreEqual(1080d, rx);
        Assert.AreEqual(48.5d, ry);
        Assert.AreEqual(800d, rw);
        Assert.AreEqual(600d, rh);

        IReadOnlyDictionary<string, object?> pointDict = (IReadOnlyDictionary<string, object?>)deserialized["SamplePoint"]!;
        Assert.IsTrue(LocalSettingsJson.TryReadPointValues(pointDict, out double px, out double py));
        Assert.AreEqual(-120d, px);
        Assert.AreEqual(64d, py);

        IReadOnlyDictionary<string, object?> sizeDict = (IReadOnlyDictionary<string, object?>)deserialized["SampleSize"]!;
        Assert.IsTrue(LocalSettingsJson.TryReadSizeValues(sizeDict, out double sw, out double sh));
        Assert.AreEqual(640d, sw);
        Assert.AreEqual(480d, sh);

        IReadOnlyDictionary<string, object?> invalidDict = (IReadOnlyDictionary<string, object?>)deserialized["InvalidRect"]!;
        Assert.IsFalse(LocalSettingsJson.TryReadRectValues(invalidDict, out _, out _, out _, out _));
    }
}
