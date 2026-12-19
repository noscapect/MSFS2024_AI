using Msfs2024Ai.Copilot.Domain;
using Msfs2024Ai.Copilot.Procedures;

namespace Msfs2024Ai.Copilot.FullFlight;

internal static class A320AirborneFlows
{
    internal static bool ReachArrivalQnh(int level, double altitude, double selected,
        bool approachCleared, double? distanceNm)
    {
        if (level <= 0) return false;
        if (altitude <= level + 50) return true;
        // MSFS may level off one FCU increment above the published transition.
        return approachCleared && distanceNm is >= 0 and <= 30
            && selected <= level + 100 && altitude <= level + 150;
    }

    // Use the navdata FAF altitude. The nominal 3-degree path only checks
    // whether a level intercept is still attainable on this simulator pass.
    internal static int? InterceptTarget(int? elevation, int? faf, double? distance, double courseError,
        double altitude, int selected, bool restricted, bool glideCaptured)
    {
        if (restricted || glideCaptured || elevation is not int threshold || distance is not (>= 7 and <= 25)
            || !(courseError <= 55) || !(altitude > threshold)) return null;
        if (faf is not int fix || fix - threshold is < 1200 or > 6000) return null;
        var target = (int)Math.Ceiling(fix / 100.0) * 100;
        if (target >= selected || target >= altitude || target < 1000) return null;
        var interceptNm = (target - threshold - 50) / 318.0;
        // Reserve half a mile for leveling off. Above the nominal beam now
        // can still mean below it at the FAF after a normal open descent.
        var remaining = distance.Value - interceptNm;
        if (remaining < 1 || altitude - target > (remaining - 0.5) * 400) return null;
        return target;
    }

    internal static bool CanArmIls(bool tuned, bool localizer, bool cleared, double? distanceNm,
        double courseError, bool armed, bool captured) =>
        tuned && localizer && cleared && distanceNm is >= 1 and <= 23
        && courseError <= 65 && !armed && !captured;

    internal static bool CanEngageArrivalAp2(A320FlightSensors data, bool tuned, bool cleared) =>
        tuned && cleared && data.OnGround == 0 && data.Ap1Engaged && data.Ap2Light == 0
        && (data.ApproachArmed || data.IlsCaptured);

    internal static bool UseOpenDescent(bool managedHeading, bool glideSlopeCaptured, bool descentClearance,
        bool radarVector) => !managedHeading && !glideSlopeCaptured && descentClearance && radarVector;

    internal static int ApproachAltitude(int clearedFeet, int? finalFixFeet, bool clearedToFollowPublished) =>
        clearedToFollowPublished && finalFixFeet is int fix
            ? Math.Min(clearedFeet, (int)Math.Ceiling(fix / 100.0) * 100) : clearedFeet;

    internal static bool CanTrackArrivalHeading(A320FlightSensors data, bool landingVerified, bool vectorHasPriority) =>
        data.Ap1Engaged && data.OnGround == 0 && !landingVerified && (vectorHasPriority
            || !data.ApproachArmed && data.LocalizerCaptured == 0 && data.GlideSlopeCaptured == 0);

    // A lower ATC level can interrupt climb without starting the arrival.
    internal static bool CanEnterArrival(bool cruiseCompleted, double? distanceNm, double verticalSpeed,
        bool descentClearance, bool approachClearance) =>
        verticalSpeed <= 250 && (descentClearance || approachClearance)
        && (cruiseCompleted || distanceNm is > 0 and <= 45);

    public static readonly ProcedureDefinition BeforeTakeoff = WithVerification(A320ProcedureLibrary.BeforeTakeoff,
        ("captain-briefing", "Departure runway, performance and climb reviewed", state => state.FullFlightTakeoffBriefed),
        ("fo-engine-anti-ice", "Engine anti-ice verified for simulator conditions", state => state.FullFlightAntiIceSet),
        ("fo-takeoff-clearance", "Tower takeoff clearance received", state => state.TakeoffClearanceReceived));

    public static readonly ProcedureDefinition TakeoffAndClimb = WithClimbLighting(WithVerification(A320ProcedureLibrary.TakeoffAndClimb,
        ("fo-v1", "V1", state => state.FullFlightV1Reached),
        ("fo-rotate", "Rotate", state => state.FullFlightRotationStarted),
        ("captain-autopilot", "AP1 engaged", state => state.FullFlightAp1Verified),
        ("captain-climb-detent", "Both thrust levers in CLB", state => state.FullFlightClimbThrust),
        ("fo-flaps", "Flaps and slats retracted", state => state.FullFlightFlapsClean),
        ("above-ten-thousand", "10,000 feet passed", state => state.FullFlightClimbLightsReady)));

    public static readonly ProcedureDefinition Cruise = WithVerification(A320ProcedureLibrary.Cruise,
        ("cruise-established", "Managed cruise established at the cleared flight level", state => state.FullFlightCruiseEstablished),
        ("smooth-cruise", "Smooth cruise conditions", state => state.FullFlightCruiseStable));

    public static readonly ProcedureDefinition DescentPreparation = WithVerification(A320ProcedureLibrary.DescentPreparation,
        ("captain-arrival-data", "Destination runway and ILS loaded", state => state.FullFlightArrivalIlsReady),
        ("captain-destination-data", "MCDU PERF APPR weather and radio minimum submitted", state => state.FullFlightDestinationSubmitted),
        ("captain-descent-review", "Arrival descent active", state => state.FullFlightArrivalStarted));

    public static readonly ProcedureDefinition ApproachAndLanding = WithVerification(A320ProcedureLibrary.ApproachAndLanding,
        ("fo-approaching-minimums", "Approaching minimums", state => state.DecisionHeightFeet <= 0
            || state.RadioHeightFeet <= state.DecisionHeightFeet + 100),
        ("fo-minimums", "Minimums", state => state.DecisionHeightFeet <= 0 || state.RadioHeightFeet <= state.DecisionHeightFeet),
        ("captain-landing", "Autoland touchdown verified", state => state.FullFlightLandingVerified));

    public static readonly ProcedureDefinition AfterLanding = WithVerification(A320ProcedureLibrary.AfterLandingAndTaxi,
        ("captain-runway-exit", "Landing runway vacated", state => state.FullFlightRunwayVacated));

    public static readonly ProcedureDefinition Turnaround = CreateTurnaround();

    private static ProcedureDefinition CreateTurnaround()
    {
        var standard = A320ProcedureLibrary.ParkingAndShutdown;
        var powered = WithVerification(standard,
            ("captain-park", "Aircraft parked at the assigned stand", state => state.FullFlightParkedAtStand),
            ("shutdown-power", "APU supplying turnaround power", A320ParkedDeparture.HasApuElectricalPower),
            ("captain-engine-shutdown", "Both engine masters OFF and engines stopped",
                state => !state.A320Engine1MasterOn && !state.A320Engine2MasterOn && state.EnginesOff));
        return new ProcedureDefinition(standard.Id, standard.Name,
            powered.Steps.TakeWhile(step => step.Id != "secure-decision").Concat(new[]
            {
                new ProcedureStep("turnaround-deboarding", "Arrival passenger service resolved", ProcedureStepKind.Observe,
                    state => state.FullFlightTurnaroundPassengerServiceResolved, CrewRole.FirstOfficer)
            }).ToArray());
    }

    public static ProcedureDefinition? RegularFlow(ProcedureDefinition? definition) =>
        definition == BeforeTakeoff ? A320ProcedureLibrary.BeforeTakeoff
        : definition == TakeoffAndClimb ? A320ProcedureLibrary.TakeoffAndClimb
        : definition == Cruise ? A320ProcedureLibrary.Cruise
        : definition == DescentPreparation ? A320ProcedureLibrary.DescentPreparation
        : definition == ApproachAndLanding ? A320ProcedureLibrary.ApproachAndLanding
        : definition == AfterLanding ? A320ProcedureLibrary.AfterLandingAndTaxi
        : definition == Turnaround ? A320ProcedureLibrary.ParkingAndShutdown : null;

    public static bool Owns(ProcedureDefinition definition) =>
        definition == BeforeTakeoff || definition == TakeoffAndClimb || definition == Cruise
        || definition == DescentPreparation || definition == ApproachAndLanding
        || definition == AfterLanding || definition == Turnaround;

    private static ProcedureDefinition WithClimbLighting(ProcedureDefinition flow)
    {
        var steps = flow.Steps.Select(step => step.Id is "fo-runway-turnoff-off" or "fo-landing-lights-off"
            ? new ProcedureStep(step.Id, step.Label + " above 10,000 feet", step.Kind,
                state => state.FullFlightCruiseBelowLightingThreshold || step.IsComplete(state),
                step.AssignedRole, step.Command)
            : step).ToArray();
        return new ProcedureDefinition(flow.Id, flow.Name, steps);
    }

    private static ProcedureDefinition WithVerification(ProcedureDefinition original,
        params (string Id, string Label, Func<AircraftState, bool> Verified)[] overrides)
    {
        var steps = original.Steps.Select(step =>
        {
            foreach (var replacement in overrides)
                if (replacement.Id == step.Id)
                    return new ProcedureStep(step.Id, replacement.Label, ProcedureStepKind.Observe,
                        replacement.Verified, step.AssignedRole);
            return step;
        }).ToArray();
        return new ProcedureDefinition(original.Id, original.Name, steps);
    }
}
