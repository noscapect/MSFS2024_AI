using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.SimBrief;

namespace Copilot.Tests;

[TestClass]
public sealed class A320ArrivalProfileTests
{
    [TestMethod]
    public void StartsBeforeTodButOnlyAfterClimb()
    {
        var plan = SimBriefJsonMapper.Parse("""
            {"destination":{"pos_lat":0,"pos_long":0},"navlog":[
              {"ident":"TOD","pos_lat":1.5,"pos_long":0},
              {"ident":"REDFA","stage":"DSC","pos_lat":1.4,"pos_long":0,"altitude_feet":23000},
              {"ident":"SULUT","stage":"DSC","pos_lat":0.8,"pos_long":0,"altitude_feet":16500}]}
            """, DateTime.UtcNow);
        var profile = new A320ArrivalProfile(plan);
        var data = new A320FlightSensors { Latitude = 2, Altitude = 25000, GroundSpeed = 475, Ap1Light = 1 };
        Assert.AreEqual(90d, profile.TopOfDescent!.Value, 0.01);
        Assert.IsFalse(profile.Update(data, null, null, true, false));
        data.Latitude = 93d / 60;
        Assert.IsFalse(profile.Update(data, null, null, false, false));
        Assert.IsTrue(profile.Update(data, null, null, true, false));
        Assert.AreEqual(23000, profile.Resolve(25000, false));
        Assert.AreEqual(10000, profile.Resolve(10000, false));
        Assert.AreEqual(25000, profile.Resolve(25000, true));
        data.Latitude = 85d / 60;
        Assert.IsTrue(profile.Update(data, null, null, false, true));
        Assert.AreEqual(16500, profile.Target);
        Assert.AreEqual(2000, profile.Resolve(4100, false, 2000));
        Assert.AreEqual(4100, profile.Resolve(4100, true, 2000));
    }

    [TestMethod]
    public void RejectsDivergingVectorsOnEitherSideOfFinal()
    {
        var ils = new A320TabletLoading.ArrivalIls(110100000, 0, 0, 2000, 0, 0, 0, 1);
        foreach (var side in new[] { -1, 1 })
        {
            var data = new A320FlightSensors { Latitude = -16d / 60, Longitude = side * 2d / 60 };
            var final = A320ArrivalProfile.Geometry(ils, data)!.Value;
            Assert.AreEqual(15d, final.Along, 0.01);
            Assert.AreEqual(side * 2d, final.Cross, 0.01);
            Assert.IsFalse(final.AcceptVector(side * 20, 0, 10));
            Assert.IsTrue(final.AcceptVector(final.InterceptHeading(0, 10), 0, 10));
        }
        var near = new A320ArrivalProfile.Final(6, 0, 0);
        var past = new A320ArrivalProfile.Final(5.3, 0.15, 183);
        Assert.IsTrue(past.Missed(2003, 2000, 6.1, true, false));
        Assert.IsFalse(past.Missed(1750, 2000, 6.1, true, false));
        Assert.IsFalse(past.Missed(2003, 2000, 6.1, true, true));
        Assert.IsTrue(near.Missed(4000, 2000, 6, true, false));
        Assert.IsFalse(near.Missed(2000, 2000, 6, true, true));
    }

    [TestMethod]
    public void NativeFallbackRequiresTheSameSimBriefRelease()
    {
        var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString()));
        var path = System.IO.Path.Combine(folder.FullName, "simbrief.xml");
        try
        {
            System.IO.File.WriteAllText(path, """
                <OFP><origin><icao_code>EGLL</icao_code></origin><destination><icao_code>EHAM</icao_code></destination>
                <aircraft><icaocode>A20N</icaocode></aircraft><params><time_generated>1700000000</time_generated></params>
                <navlog><fix><ident>TOD</ident><pos_lat>52</pos_lat><pos_long>2</pos_long><altitude_feet>25000</altitude_feet></fix></navlog></OFP>
                """);
            var plan = new ImportedFlightPlan { OriginIcao = "EGLL", DestinationIcao = "EHAM",
                GeneratedUtc = DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime };
            Assert.AreEqual("TOD", A320NativeSimBrief.ArrivalFixes(plan, folder.FullName).Single().Identifier);
            plan.GeneratedUtc = plan.GeneratedUtc.Value.AddSeconds(1);
            Assert.AreEqual(0, A320NativeSimBrief.ArrivalFixes(plan, folder.FullName).Count);
        }
        finally
        {
            System.IO.File.Delete(path);
            folder.Delete();
        }
    }

    [TestMethod]
    public void FrameGraceRequiresAirborneApAndEndsBeforeFinal()
    {
        var data = new A320FlightSensors { Ap1Light = 1, Agl = 9800 };
        var delay = TimeSpan.FromSeconds(9);
        Assert.IsTrue(data.CanWaitForFrames(delay));
        Assert.IsFalse(data.CanWaitForFrames(TimeSpan.FromSeconds(30)));
        data.Ap1Light = 0;
        Assert.IsFalse(data.CanWaitForFrames(delay));
        data.Ap1Light = 1;
        data.GlideSlopeCaptured = 1;
        Assert.IsFalse(data.CanWaitForFrames(delay));
        data.GlideSlopeCaptured = 0;
        data.Agl = 1500;
        Assert.IsFalse(data.CanWaitForFrames(delay));
    }

    [TestMethod]
    public void LeadsTheTurnFrom122Onto181AndCorrectsAnOvershoot()
    {
        var inbound = new A320ArrivalProfile.Final(12, 0.6, 183);
        Assert.IsTrue(inbound.CanGuide(59, false));
        Assert.IsFalse(inbound.CanGuide(150, false));
        Assert.AreEqual(181, inbound.InterceptHeading(181, 10, -59, 224));
        var crossed = new A320ArrivalProfile.Final(11, -1.5, 183);
        Assert.IsTrue(crossed.CanGuide(59, true));
        Assert.AreEqual(211, crossed.InterceptHeading(181, 10, -59, 224));
        Assert.IsFalse(crossed.AcceptVector(122, 181, 10));
        Assert.IsFalse(new A320ArrivalProfile.Final(-1, 0, 183).CanGuide(0, true));
    }

    [TestMethod]
    public void ClearedLocalizerVectorCanInterceptFromEitherSideAtMoreThanThirtyDegrees()
    {
        var west = new A320ArrivalProfile.Final(18, -5, 183);
        var east = new A320ArrivalProfile.Final(18, 5, 183);
        Assert.IsTrue(west.AcceptVector(225, 181, 0, maximumAngle: 65));
        Assert.IsTrue(east.AcceptVector(140, 181, 0, maximumAngle: 65));
        Assert.IsFalse(west.AcceptVector(140, 181, 0, maximumAngle: 65));
        Assert.IsFalse(east.AcceptVector(225, 181, 0, maximumAngle: 65));
    }

    [TestMethod]
    public void DownwindDistanceDoesNotForceTerminalDescent()
    {
        var ils = new A320TabletLoading.ArrivalIls(110100000, 180, 7, 2000, 0, 0, 180, 0);
        var data = new A320FlightSensors { Latitude = 5d / 60, Longitude = -11d / 60,
            MagneticHeading = 19, Ap1Light = 1, ManagedHeadingDot = 1, ManagedHeadingDashed = 1,
            GroundSpeed = 230, Altitude = 10000 };
        var profile = new A320ArrivalProfile(new ImportedFlightPlan());
        Assert.IsTrue(profile.Update(data, ils, null, false, true));
        Assert.IsTrue(profile.Distance < 13);
        Assert.IsTrue(profile.Target >= 5000 && profile.Target < 10000);
        Assert.AreEqual(0d, profile.HeightError);
        Assert.AreEqual(15000, profile.Resolve(15000, true));
        data.ManagedHeadingDot = 0;
        var vector = new A320ArrivalProfile(new ImportedFlightPlan());
        Assert.IsFalse(vector.Update(data, ils, null, false, true));
        Assert.AreEqual(0, vector.Target);
    }

    [TestMethod]
    public void ReleasesDescentDragBeforeCapture()
    {
        var data = new A320FlightSensors { Ap1Light = 1, Altitude = 9000, Agl = 8900, Ias = 260, SelectedAltitude = 5000 };
        Assert.IsTrue(A320ArrivalProfile.UseDrag(1500, false, data, false));
        Assert.IsTrue(A320ArrivalProfile.UseDrag(700, true, data, false));
        Assert.IsFalse(A320ArrivalProfile.UseDrag(350, true, data, false));
        data.ApproachArm = 1;
        Assert.IsFalse(A320ArrivalProfile.UseDrag(1500, true, data, false));
    }
}
