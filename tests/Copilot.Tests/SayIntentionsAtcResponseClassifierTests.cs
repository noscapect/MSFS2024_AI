using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.SayIntentions;

namespace Copilot.Tests;

[TestClass]
public sealed class SayIntentionsAtcResponseClassifierTests
{
    [TestMethod]
    [DataRow("{\"api_key\":\"test\",\"flight_id\":\"123\"}", null)]
    [DataRow("{\"api_key\":\"test\",\"flight_id\":\"123\",\"cleared_for_takeoff\":\"\"}", "")]
    [DataRow("{\"api_key\":\"test\",\"flight_id\":\"123\",\"current_airport\":\"EBBR\",\"cleared_for_takeoff\":\" 25r \"}", "25R")]
    public void LiveFlightDistinguishesActiveClearanceFromAnEmptyOrUnsupportedField(string details, string? runway)
    {
        Assert.IsTrue(SayIntentionsFlightContext.TryParse("{\"flight_details\":" + details + "}", out var context));
        Assert.AreEqual(runway, context!.TakeoffClearanceRunway);
    }

    [TestMethod]
    public void TakeoffClearanceIssuedDuringTaxiCanBeReusedUntilSuperseded()
    {
        var now = new DateTimeOffset(2026, 12, 19, 14, 7, 37, TimeSpan.Zero);
        var age = TimeSpan.FromMinutes(2);
        var clearance = new SayIntentionsCommunication
        {
            Id = 40, Channel = "COM1", TimestampUtc = now.AddSeconds(-16).ToString("O"),
            OutgoingMessage = "Brussels Tower, Runway 25R, Winds 180 at 11, cleared for takeoff."
        };
        var readback = new SayIntentionsCommunication
        {
            Id = 41, Channel = "COM1", TimestampUtc = now.AddSeconds(-12).ToString("O"),
            IncomingMessage = "Runway 25R, cleared for takeoff."
        };
        var hold = new SayIntentionsCommunication
        {
            Id = 42, Channel = "COM1", TimestampUtc = now.AddSeconds(-4).ToString("O"),
            OutgoingMessage = "Hold short of runway 25R."
        };
        Assert.AreSame(clearance, Msfs2024Ai.Copilot.CopilotService.CurrentSayIntentionsTakeoffClearance(
            new[] { clearance, readback }, now, age));
        Assert.IsNull(Msfs2024Ai.Copilot.CopilotService.CurrentSayIntentionsTakeoffClearance(
            new[] { clearance, readback, hold }, now, age));
        Assert.IsNull(Msfs2024Ai.Copilot.CopilotService.CurrentSayIntentionsTakeoffClearance(
            new[] { clearance }, now.AddMinutes(2), age));
    }

    [TestMethod]
    public void RecentCommunicationUsesUtcTimestampAndBoundedAge()
    {
        var now = new DateTimeOffset(2026, 7, 18, 22, 35, 0, TimeSpan.Zero);

        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsRecent(
            "2026-07-18 22:31:38",
            now,
            TimeSpan.FromMinutes(10)));
        Assert.IsFalse(SayIntentionsAtcResponseClassifier.IsRecent(
            "2026-07-18 22:20:00",
            now,
            TimeSpan.FromMinutes(10)));
    }

    [TestMethod]
    public void FindsAutomaticTakeoffClearanceObtainedBeforeCheckpoint()
    {
        var clearance = new SayIntentionsCommunication
        {
            Id = 42,
            TimestampUtc = "2026-07-18 22:31:38",
            Station = "Brussels Tower",
            OutgoingMessage =
                "Brussels Tower, Runway two-five-right, Winds 320 at 5, cleared for takeoff.",
            IncomingMessage = "Holding short 25R, ready for departure"
        };

        var match = SayIntentionsAtcResponseClassifier.FindRecentClearance(
            "fo-takeoff-clearance",
            new[] { clearance },
            0,
            new DateTimeOffset(2026, 7, 18, 22, 32, 6, TimeSpan.Zero),
            TimeSpan.FromMinutes(10));

        Assert.AreSame(clearance, match);
        Assert.IsNull(SayIntentionsAtcResponseClassifier.FindRecentClearance(
            "fo-takeoff-clearance",
            new[] { clearance },
            42,
            new DateTimeOffset(2026, 7, 18, 22, 32, 6, TimeSpan.Zero),
            TimeSpan.FromMinutes(10)));
    }

    [TestMethod]
    public void IfrAcceptsCompleteIssuedClearanceWithoutSeparateReadback()
    {
        Assert.IsFalse(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-ifr-clearance",
            "Cleared to Schiphol via the LNO1R departure."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-ifr-clearance",
            "Cleared to Schiphol via the HELE4G departure. Runway 25R. Initial climb FL060. Squawk 4773.",
            "We're ready to receive our IFR clearance."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-ifr-clearance",
            "Cleared to Schiphol via the HELE4G departure. Runway 25R. Initial climb FL060. Squawk 4773.",
            "Cleared to Schiphol via HELE4G departure, runway 25R. Initial climb FL060. Squawk 4773."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-ifr-clearance",
            "Readback correct. Contact tower on 118.105."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-ifr-clearance",
            "Cleared to Schiphol via the HELE4G departure, then as filed. Runway 25R. Initial climb FL060. Departure on 126.63. Squawk 2722. And have you got information Bravo?",
            "We're ready to receive our IFR clearance."));
    }

    [TestMethod]
    public void FindsIssuedIfrClearanceWithOrWithoutSeparateCopilotReadback()
    {
        var requestAndClearance = new SayIntentionsCommunication
        {
            Id = 51664729,
            TimestampUtc = "2026-07-28 21:28:03",
            IncomingMessage = "We're ready to receive our IFR clearance.",
            OutgoingMessage =
                "Cleared to Schiphol via the HELE4G departure. Runway 25R. Initial climb FL060. Squawk 4773."
        };
        var readback = new SayIntentionsCommunication
        {
            Id = 51665017,
            TimestampUtc = "2026-07-28 21:29:00",
            IncomingMessage =
                "Cleared to Schiphol via HELE4G departure, runway 25R. Initial climb FL060. Squawk 4773."
        };

        Assert.AreSame(
            requestAndClearance,
            SayIntentionsAtcResponseClassifier.FindRecentClearance(
                "captain-ifr-clearance",
                new[] { requestAndClearance, readback },
                0,
                new DateTimeOffset(2026, 7, 28, 21, 29, 10, TimeSpan.Zero),
                TimeSpan.FromMinutes(10)));
        Assert.AreSame(requestAndClearance, SayIntentionsAtcResponseClassifier.FindRecentClearance(
            "captain-ifr-clearance",
            new[] { requestAndClearance },
            0,
            new DateTimeOffset(2026, 7, 28, 21, 29, 10, TimeSpan.Zero),
            TimeSpan.FromMinutes(10)));
    }

    [TestMethod]
    public void OperationalClearancesMatchOnlyTheirOwnCheckpoint()
    {
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-pushback-clearance",
            "Pushback and start approved, face west."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-pushback-clearance",
            "Push and start approved. Face North-East."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-pushback-clearance",
            "Push and start approved. Face South-West."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "fo-taxi-clearance",
            "Taxi runway 24 via Alpha, hold short."));
        Assert.IsTrue(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "fo-takeoff-clearance",
            "Runway 24, cleared for takeoff."));
        Assert.IsFalse(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "fo-takeoff-clearance",
            "Line up and wait runway 24."));
    }

    [TestMethod]
    public void DenialsAndStandbyDoNotCompleteCheckpoint()
    {
        Assert.IsFalse(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "fo-taxi-clearance",
            "Unable taxi clearance, stand by."));
        Assert.IsFalse(SayIntentionsAtcResponseClassifier.IsClearanceResponse(
            "captain-pushback-clearance",
            "Push and start denied. Face North-East."));
    }
}
