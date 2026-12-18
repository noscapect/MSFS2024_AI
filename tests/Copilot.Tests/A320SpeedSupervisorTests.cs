using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.FullFlight;
using Command = Msfs2024Ai.Copilot.FullFlight.A320SpeedSupervisor.Action;

namespace Copilot.Tests;

[TestClass]
public sealed class A320SpeedSupervisorTests
{
    private static A320FlightSensors Cruise() => new()
    {
        Agl = 15000, SpeedDot = 1, SpeedDashed = 1, AutoThrottleActive = 1,
        Throttle1 = 75, Throttle2 = 75, Ias = 302, SelectedSpeed = 302
    };

    [TestMethod]
    public void RestoresManagedSpeedOnlyAfterSustainedSelection()
    {
        var control = new A320SpeedSupervisor();
        var data = Cruise();
        var now = DateTime.UtcNow;
        data.SpeedDashed = 0;
        Assert.AreEqual(Command.None, control.Update(data, now));
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(2)));
        data.SpeedDot = 0;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(3)));
        Assert.AreEqual(Command.ManagedSpeed, control.Update(data, now.AddSeconds(5)));
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(6)));
        data.SpeedDot = data.SpeedDashed = 1;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(7)));
    }

    [TestMethod]
    public void NativeThrustOverridesGenericZerosAndUnconfirmedCommandsAreRetried()
    {
        var control = new A320SpeedSupervisor();
        var data = Cruise();
        data.AutoThrottleActive = 0;
        data.Ap1Light = 1;
        var now = DateTime.UtcNow;
        for (int i = 0; i <= 16; i++)
            Assert.AreEqual(i >= 4 && i % 4 == 0 ? Command.EngageThrust : Command.None, control.Update(data, now.AddSeconds(i)));
        data.NativeAtOn = data.NativeAthrLight = 1;
        data.SpeedDot = 0;
        for (int i = 17; i < 22; i++)
            Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(i), speedRestricted: true));
        data.NativeAtOn = data.NativeAthrLight = 0;
        control.Update(data, now.AddSeconds(22), true);
        Assert.AreEqual(Command.EngageThrust, control.Update(data, now.AddSeconds(23), true));
    }

    [TestMethod]
    public void DisconnectNeedsKnownSignalClimbDetentAndFreshFrames()
    {
        var control = new A320SpeedSupervisor();
        var data = Cruise();
        var now = DateTime.UtcNow;
        data.AutoThrottleActive = 0;
        Assert.AreEqual(Command.None, control.Update(data, now));
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(2)));
        data.AutoThrottleArmed = 1;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(3)));
        data.AutoThrottleArmed = 0;
        data.Throttle1 = 95;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(4)));
        data.Throttle1 = 75;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(5)));
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(10)));
        Assert.AreEqual(Command.EngageThrust, control.Update(data, now.AddSeconds(11)));
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(12)));
        data.AutoThrottleActive = 1;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(13)));
        Assert.IsTrue(control.Report);
    }

    [TestMethod]
    public void RecoveryWaitsForClbAndConfirmsActiveThrustAfterARetry()
    {
        var control = new A320SpeedSupervisor();
        var data = Cruise();
        var now = DateTime.UtcNow;
        data.AutoThrottleActive = 0;
        data.NativeAtOn = data.NativeAthrLight = 1;
        control.Update(data, now);
        data.NativeAtOn = data.NativeAthrLight = 0;
        data.Throttle1 = 50;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(1), climbThrustLimited: true));
        data.Throttle1 = 75;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(2), climbThrustLimited: true));
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(3)));
        Assert.AreEqual(Command.EngageThrust, control.Update(data, now.AddSeconds(4)));
        Assert.AreEqual(1, control.ThrustEngagementAttempts);
        Assert.IsFalse(control.ThrustEngagementVerified);
        for (var second = 5; second < 8; second++)
            Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(second)));
        Assert.AreEqual(Command.EngageThrust, control.Update(data, now.AddSeconds(8)));
        Assert.AreEqual(2, control.ThrustEngagementAttempts);
        data.NativeAthrLight = 1;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(9)));
        Assert.IsFalse(control.ThrustEngagementVerified, "The button light alone does not confirm active thrust.");
        data.NativeAtOn = 1;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(10)));
        Assert.IsTrue(control.ThrustEngagementVerified);
        Assert.AreEqual(0, control.ThrustEngagementAttempts);
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(11)));
        Assert.IsFalse(control.ThrustEngagementVerified);
    }

    [TestMethod]
    public void HighThrustAtLevelOffIsCaughtBeforeOverspeedEvenWithActiveReadback()
    {
        var control = new A320SpeedSupervisor();
        var data = Cruise();
        var now = DateTime.UtcNow;
        data.N1First = data.N1Second = 89;
        data.Ias = 316;
        control.Update(data, now);
        data.Ias = 319;
        Assert.AreEqual(Command.None, control.Update(data, now.AddSeconds(2)));
        Assert.IsTrue(control.Limiting);
        data.Ias = 306;
        control.Update(data, now.AddSeconds(4));
        Assert.IsFalse(control.Limiting);
        data.VerticalSpeed = 2200;
        data.Ias = 325;
        control.Update(data, now.AddSeconds(6));
        Assert.IsFalse(control.Limiting);
    }
}
