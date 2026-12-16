using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.FullFlight;

namespace Copilot.Tests;

[TestClass]
public sealed class A320IlsTrackingTests
{
    private static readonly A320TabletLoading.ArrivalIls Ils = new(110100000, 181, 7, 2000, 0, 0, 180);
    private static A320FlightSensors Final() => new()
    {
        Latitude = 1.6 / 60, MagneticHeading = 183.4, Ap1Light = 1, Ap2Light = 1,
        Nav3Mhz = 110.1, Nav3Loc = 1, Nav3Gs = 1, Nav3Cdi = -0.31, Nav3Gsi = 0.94,
        GroundSpeed = 120, VerticalSpeed = -566, Agl = 567
    };

    private static A320FlightSensors Track(A320FlightSensors raw)
    {
        var tracker = new A320IlsTracking();
        var now = DateTime.UtcNow;
        var sample = raw;
        for (var i = 0; i <= 6; i++)
        {
            sample = raw;
            tracker.Update(ref sample, Ils, now.AddMilliseconds(500 * i));
            if (i < 4) Assert.IsFalse(sample.IlsCaptured);
        }
        return sample;
    }

    [TestMethod]
    public void TracksDualApWithZeroGenericFlags()
    {
        var data = Final();
        Assert.IsTrue(data.ApproachArmed);
        Assert.IsFalse(data.IlsCaptured);
        Assert.IsTrue(Track(data).IlsCaptured);
        data.Nav3Cdi = -0.67;
        data.Nav3Gsi = -1.62;
        data.VerticalSpeed = -637;
        data.Agl = 452;
        Assert.IsTrue(Track(data).IlsCaptured);
        data.VerticalSpeed = 0;
        var level = Track(data);
        Assert.IsTrue(level.LocalizerCaptured != 0);
        Assert.IsFalse(level.IlsCaptured);
    }

    [TestMethod]
    public void RejectsWrongFrequencySplitReceiversAndDivergence()
    {
        var data = Final();
        data.Nav3Mhz = 109.9;
        Assert.IsFalse(Track(data).IlsCaptured);
        data = Final();
        data.Nav3Gs = 0;
        data.Nav4Mhz = 110.1;
        data.Nav4Gs = 1;
        Assert.IsFalse(Track(data).IlsCaptured);
        data.Nav4Loc = 1;
        Assert.IsTrue(Track(data).IlsCaptured);
        data.Nav4Gsi = 60;
        Assert.IsFalse(Track(data).IlsCaptured);
        data = Final();
        data.Nav3Cdi = 75;
        Assert.IsFalse(Track(data).IlsCaptured);
        data = Final();
        data.MagneticHeading = 1;
        Assert.IsFalse(Track(data).IlsCaptured);
        data = Final();
        data.Ap1Light = 0;
        Assert.IsFalse(Track(data).IlsCaptured);
    }
}
