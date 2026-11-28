using Msfs2024Ai.Copilot.Procedures;

namespace Msfs2024Ai.Copilot.FullFlight;

internal static class A320AirborneFlows
{
    public static readonly ProcedureDefinition BeforeTakeoff = WithVerification(A320ProcedureLibrary.BeforeTakeoff,
        ("captain-briefing", "Departure runway, performance and climb reviewed", state => state.FullFlightTakeoffBriefed),
        ("fo-engine-anti-ice", "Engine anti-ice verified for simulator conditions", state => state.FullFlightAntiIceSet),
        ("fo-takeoff-clearance", "MSFS Tower takeoff clearance received", state => state.TakeoffClearanceReceived));

    public static readonly ProcedureDefinition TakeoffAndClimb = WithClimbLighting(WithVerification(A320ProcedureLibrary.TakeoffAndClimb,
        ("fo-v1", "V1", state => state.FullFlightV1Reached),
        ("fo-rotate", "Rotate", state => state.FullFlightRotationStarted),
        ("captain-autopilot", "AP1 engaged", state => state.FullFlightAp1Verified),
        ("captain-climb-detent", "Both thrust levers in CLB", state => state.FullFlightClimbThrust),
        ("fo-flaps", "Flaps and slats retracted", state => state.FullFlightFlapsClean),
        ("above-ten-thousand", "Climb lighting and barometer gate", state => state.FullFlightClimbLightsReady)));

    public static readonly ProcedureDefinition Cruise = WithVerification(A320ProcedureLibrary.Cruise,
        ("cruise-established", "Managed cruise established at the cleared flight level", state => state.FullFlightCruiseEstablished),
        ("smooth-cruise", "Smooth cruise conditions", state => state.FullFlightCruiseStable));

    public static ProcedureDefinition? RegularFlow(ProcedureDefinition? definition) =>
        definition == BeforeTakeoff ? A320ProcedureLibrary.BeforeTakeoff
        : definition == TakeoffAndClimb ? A320ProcedureLibrary.TakeoffAndClimb
        : definition == Cruise ? A320ProcedureLibrary.Cruise : null;

    public static bool Owns(ProcedureDefinition definition) =>
        definition == BeforeTakeoff || definition == TakeoffAndClimb || definition == Cruise;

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
