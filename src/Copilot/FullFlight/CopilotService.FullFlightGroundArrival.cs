using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Gsx;
using Msfs2024Ai.Copilot.Procedures;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private sealed class FullFlightGroundArrival
    {
        public readonly A320TaxiFacilities Facilities = new();
        public bool FacilitiesRequested, RunwayVacated, Parked, AtStand, GsxStarted, GsxFinished, DeboardingUnavailable;
        public DateTime Started, NextExitSearch, NextAutopilotCommand, NextEngineCommand, NextGsxRequest, ParkedSince;
        public A320ArrivalGroundRoute.Exit? Exit;
        public A320ArrivalGroundRoute.StandRoute? StandRoute;
        public A320TaxiController? Driver;
        public Task<A320ArrivalTaxiClearance>? ClearanceRequest;
        public A320ArrivalTaxiClearance? Clearance;
        public string? StopReason;
    }

    private void AdvanceFullFlightGroundArrival(FullFlightAirborne flight, AircraftState state, DateTime now)
    {
        var ground = flight.GroundArrival;
        state.FullFlightLandingVerified = true;
        state.FullFlightRunwayVacated = ground.RunwayVacated;
        state.FullFlightParkedAtStand = ground.Parked;
        state.FullFlightTurnaroundPassengerServiceResolved = ground.GsxFinished || ground.DeboardingUnavailable;

        if (_procedureRunner.Status == ProcedureStatus.Failed)
            ground.StopReason ??= $"Arrival flow failed at {_procedureRunner.CurrentStep?.Label ?? "an aircraft confirmation"}.";
        if (ground.StopReason != null)
        {
            if (flight.Sensors.GroundSpeed <= 0.5)
                EndFullFlightAirborne(ground.StopReason + " Control returned.", abort: true);
            return;
        }
        if (_procedureRunner.Definition == A320AirborneFlows.ApproachAndLanding
            && _procedureRunner.Status == ProcedureStatus.Completed)
            StartProcedure(A320AirborneFlows.AfterLanding);

        if (!ground.AtStand) return;
        if (state.GroundSpeedKnots > 0.5 || ground.Parked && !state.ParkingBrakeSet)
        {
            ground.StopReason = "The aircraft moved after the assigned stand was reached.";
            return;
        }
        if (!state.ParkingBrakeSet) return;
        ground.Parked = true;
        if (_procedureRunner.Definition == A320AirborneFlows.AfterLanding
            && _procedureRunner.Status == ProcedureStatus.Completed)
        {
            ground.ParkedSince = now;
            StartProcedure(A320AirborneFlows.Turnaround);
        }
        if (_procedureRunner.Definition != A320AirborneFlows.Turnaround)
        {
            if (now - ground.ParkedSince > TimeSpan.FromMinutes(3))
                ground.StopReason = $"After-landing checks did not complete at {_procedureRunner.CurrentStep?.Label ?? "the gate"}.";
            return;
        }
        if (!A320ParkedDeparture.HasApuElectricalPower(state))
        {
            flight.Status = "Parking brake set. Waiting for verified APU power before shutting down the engines.";
            if (state.ApuAvailable && !state.ApuGeneratorSwitchOn && now >= ground.NextEngineCommand)
            {
                ground.NextEngineCommand = now.AddSeconds(5);
                ExecuteCommand("apu-generator on", fromFullFlight: true);
            }
            if (now - ground.ParkedSince > TimeSpan.FromMinutes(3))
                ground.StopReason = "APU power did not verify at the gate.";
            return;
        }
        if (!state.EnginesOff || state.A320Engine1MasterOn || state.A320Engine2MasterOn)
        {
            if (now >= ground.NextEngineCommand)
            {
                ground.NextEngineCommand = now.AddSeconds(5);
                if (state.A320Engine1MasterOn) SendA320FlightCommand("0 (>L:INI_MIXTURE_RATIO1_HANDLE)");
                if (state.A320Engine2MasterOn) SendA320FlightCommand("0 (>L:INI_MIXTURE_RATIO2_HANDLE)");
            }
            if (now - ground.ParkedSince > TimeSpan.FromMinutes(3))
                ground.StopReason = "Engine shutdown did not verify at the gate.";
            return;
        }
        AdvanceTurnaroundDeboarding(flight, ground, now);
        if (_procedureRunner.Status == ProcedureStatus.Completed)
        {
            var service = ground.GsxFinished ? "GSX deboarding complete."
                : "Passenger deboarding unavailable without a connected GSX service.";
            EndFullFlightAirborne($"Full Flight parked at {ground.Clearance!.Stand}. Engines off and APU supplying power for the next flight. {service}",
                abort: false);
        }
    }

    private void DriveArrivalGround(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        var ground = flight.GroundArrival;
        if (ground.Started == default) ground.Started = now;
        if (ground.AtStand || ground.StopReason != null)
        {
            if (!data.Idle) SendFlightThrottle(flight.Throttle.Commands(0));
            if (data.GroundSpeed > 0.5) SendTaxiGroundControls(0, 0.9);
            else if (data.ParkingBrake == 0) SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, 1);
            else SendTaxiGroundControls(0, 0);
            return;
        }
        if (!data.ValidFlightParameters || ground.RunwayVacated && !data.WarningsClear)
        {
            ground.StopReason = "An aircraft warning or invalid telemetry interrupted arrival taxi.";
            return;
        }
        if (now - ground.Started > TimeSpan.FromMinutes(25))
        {
            ground.StopReason = "Arrival ground movement timed out.";
            return;
        }
        var position = ground.Facilities.Project(data.Latitude, data.Longitude);
        if (!ground.RunwayVacated)
        {
            if (ground.Exit == null && ground.Facilities.Received && now >= ground.NextExitSearch)
            {
                ground.NextExitSearch = now.AddSeconds(1);
                ground.Exit = ground.Facilities.PlanArrivalExit(data, flight.Plan.DestinationRunway);
                if (ground.Exit is { } exit)
                {
                    ground.Driver = new A320TaxiController(exit.Route, stopAtEndpoint: true);
                    AppendDashboardLog($"Full Flight selected runway exit {exit.Taxiway} at {exit.TurnDistance:F0} m ahead.");
                }
            }
            if (ground.Exit == null || data.GroundSpeed > 22 || data.Ap1Engaged || data.Ap2Light == 1)
            {
                if (!data.Idle) SendFlightThrottle(flight.Throttle.Commands(0));
                if (data.GroundSpeed > 25)
                {
                    if (_state?.AutobrakesActive != true) SendTaxiBrakes(0.65);
                }
                else
                {
                    if (now >= ground.NextAutopilotCommand)
                    {
                        ground.NextAutopilotCommand = now.AddSeconds(3);
                        if (data.Ap2Light == 1) SendA320FlightCommand("1 (>L:INI_AP2_BUTTON)");
                        if (data.Ap1Engaged) SendA320FlightCommand("1 (>L:INI_AP1_BUTTON)");
                    }
                    var target = ground.Exit == null ? 16 : 12;
                    var steer = ground.Exit is { } plan ? TaxiPosition.Clamp(TaxiPosition.Turn(data.Heading,
                        (plan.Route.Legs[0].End - plan.Route.Legs[0].Start).Bearing) * 0.02, -0.3, 0.3) : 0;
                    if (!data.Ap1Engaged)
                    {
                        SendTaxiGroundControls(ground.Exit == null ? 0 : steer, Math.Max(0, (data.GroundSpeed - target) * 0.07));
                        if (data.GroundSpeed < target - 3 && ground.Exit != null)
                            SendFlightThrottle(flight.Throttle.Commands(0.06));
                    }
                    if (ground.Exit == null && (data.GroundSpeed <= 2 || now - ground.Started > TimeSpan.FromSeconds(110)))
                        ground.StopReason = "No connected runway exit could be verified in the destination scenery.";
                }
                return;
            }
            if (DriveArrivalTaxiSegment(flight, data, now, position))
            {
                var exit = ground.Exit!;
                if (exit.Runway.Distance(position) < 25)
                {
                    ground.StopReason = "Could not verify the aircraft fully clear of the landing runway.";
                    return;
                }
                ground.RunwayVacated = true;
                ground.Driver = null;
                AppendDashboardLog($"Full Flight verified runway {flight.Plan.DestinationRunway} vacated at {exit.Taxiway}.");
            }
            return;
        }

        if (ground.Driver == null)
        {
            SendFlightThrottle(flight.Throttle.Commands(0));
            SendTaxiGroundControls(0, 1);
            if (data.GroundSpeed > 0.5) return;
            if (data.ParkingBrake == 0)
            {
                SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, 1);
                return;
            }
            if (ground.ClearanceRequest == null)
            {
                flight.Status = "Runway clear. Requesting the taxi route to the assigned stand.";
                ground.ClearanceRequest = RequestFullFlightArrivalTaxiAsync(flight);
                return;
            }
            if (!ground.ClearanceRequest.IsCompleted) return;
            if (ground.ClearanceRequest.Status != TaskStatus.RanToCompletion)
            {
                ground.StopReason = ground.ClearanceRequest.Exception?.GetBaseException().Message
                    ?? "The destination taxi clearance timed out.";
                return;
            }
            ground.Clearance = ground.ClearanceRequest.Result;
            ground.StandRoute = ground.Facilities.PlanArrivalStand(data, ground.Clearance);
            if (ground.StandRoute == null)
            {
                ground.StopReason = $"No connected taxi route to assigned stand {ground.Clearance.Stand} follows the clearance without crossing a runway.";
                return;
            }
            ground.Driver = new A320TaxiController(ground.StandRoute.Route, stopAtEndpoint: true);
            if (_settings.EnableGsxIntegration && _gsx.Snapshot.SelectedArrivalStand != ground.Clearance.Stand)
                _gsx.SetArrivalStandPending(ground.Clearance.Stand);
            flight.Status = $"Taxiing to assigned stand {ground.Clearance.Stand}.";
            AppendDashboardLog($"Full Flight verified taxi route to assigned stand {ground.Clearance.Stand} via {string.Join(" ", ground.Clearance.Taxiways)}.");
        }
        if (data.ParkingBrake != 0)
        {
            if (data.Idle && data.GroundSpeed <= 0.5)
                SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, 0);
            return;
        }
        if (DriveArrivalTaxiSegment(flight, data, now, position))
        {
            var stand = ground.StandRoute!;
            if ((stand.Position - position).Length > 5 || Math.Abs(TaxiPosition.Turn(data.Heading, stand.Heading)) > 25)
            {
                ground.StopReason = $"Could not verify safe alignment at stand {ground.Clearance!.Stand}.";
                return;
            }
            ground.AtStand = true;
            ground.ParkedSince = now;
            SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, 1);
        }
    }

    private bool DriveArrivalTaxiSegment(FullFlightAirborne flight, A320FlightSensors data, DateTime now, TaxiPosition position)
    {
        var ground = flight.GroundArrival;
        if (ground.Driver == null) return false;
        var control = ground.Driver.Update(position, data.Heading, data.GroundSpeed, data.GroundSpeed, now);
        if (control.Error != null)
        {
            ground.StopReason = control.Error;
            return false;
        }
        SendTaxiGroundControls(control.Steering, control.Brake);
        SendFlightThrottle(flight.Throttle.Commands(control.Brake > 0 ? 0 : control.Throttle));
        return control.AtHold;
    }

    private async Task<A320ArrivalTaxiClearance> RequestFullFlightArrivalTaxiAsync(FullFlightAirborne flight)
    {
        var token = flight.Cancellation.Token;
        if (flight.SayIntentionsSession != null)
            return await RequestFullFlightSayIntentionsClearanceAsync(flight.Plan,
                "Report clear of the landing runway, contact Ground if required, and request taxi clearance to the assigned gate with the named taxiway route.",
                A320TabletLoading.ParseArrivalTaxiClearance, token);
        var tablet = A320TabletLoading.FromPlan(flight.Plan)
            ?? throw new InvalidOperationException("The saved plan could not be used to contact destination Ground.");
        return await tablet.RequestArrivalTaxiAsync(token);
    }

    private void AdvanceTurnaroundDeboarding(FullFlightAirborne flight, FullFlightGroundArrival ground, DateTime now)
    {
        if (!_settings.EnableGsxIntegration || !_gsx.Snapshot.CouatlStarted || flight.Sensors.GsxDeboarding == 2)
        {
            if (ground.GsxStarted || _gsx.Snapshot.DeboardingRequestedThisFlight)
            {
                if (!ground.GsxFinished && now - ground.ParkedSince > TimeSpan.FromMinutes(45))
                    ground.StopReason = "GSX became unavailable before it confirmed deboarding was complete.";
                return;
            }
            ground.DeboardingUnavailable = true;
            return;
        }
        if (flight.Sensors.GsxDeboarding is 4 or 5) ground.GsxStarted = true;
        if (ground.GsxStarted && flight.Sensors.GsxDeboarding == 6) ground.GsxFinished = true;
        if (ground.GsxFinished) return;
        flight.Status = $"Parked at {ground.Clearance!.Stand} with APU power. Waiting for GSX deboarding.";
        if (!ground.GsxStarted && !_gsx.Snapshot.DeboardingRequestedThisFlight && now >= ground.NextGsxRequest)
        {
            ground.NextGsxRequest = now.AddSeconds(15);
            if (BeginGsxAction(GsxDepartureAction.Deboarding))
                _gsx.SetDeboardingRequestedThisFlight(true);
        }
        if (now - ground.ParkedSince > TimeSpan.FromMinutes(45))
            ground.StopReason = "GSX did not verify that deboarding finished.";
    }

    private bool TryAnswerFullFlightGsxTurnaroundPrompt()
    {
        var gsx = _gsx.Snapshot;
        if (_fullFlightAirborne?.GroundArrival.Parked != true || !gsx.DeboardingRequestedThisFlight
            || !gsx.MenuOpen || gsx.PendingChoice || !gsx.OwnsRemoteControl) return false;
        if (GsxPromptPolicy.FindFullFlightDepartureHandler(gsx.CurrentMenu) is not int choice) return false;
        SubmitLiveGsxChoice(choice, gsx.CurrentMenu.Choices[choice], null);
        return true;
    }
}
