using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.Diagnostics;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Procedures;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private static void ApplyArrivalClearance(FullFlightAirborne flight, A320TabletLoading.ArrivalClearance clearance)
    {
        if (clearance.Land)
        {
            Volatile.Write(ref flight.LandingClearance, clearance);
            return;
        }
        if (clearance.Heading is int heading)
        {
            var vector = Volatile.Read(ref flight.ArrivalVector);
            if (vector?.Heading != heading || clearance.LocalizerIntercept && vector.LocalizerIntercept != true)
            {
                Volatile.Write(ref flight.ArrivalVector, clearance);
                AppLog.Write($"Full Flight recorded ATC heading {heading:000}{(clearance.LocalizerIntercept ? " to intercept the localizer" : "")}.");
            }
        }
        if (clearance.Runway == null) return;
        var existing = Volatile.Read(ref flight.ApproachClearance);
        if (existing?.Runway == clearance.Runway && !clearance.AltitudeRestricted)
            return; // A duplicate readback cannot erase a subsequent altitude assignment.
        Volatile.Write(ref flight.ApproachClearance, clearance);
    }

    private void AdvanceFullFlightArrival(FullFlightAirborne flight, AircraftState state, DateTime now)
    {
        state.FullFlightArrivalStarted = true;
        state.FullFlightLandingVerified = flight.TouchdownVerified;
        if (!flight.GroundArrival.FacilitiesRequested && Connection is { } connection)
        {
            flight.GroundArrival.FacilitiesRequested = true;
            flight.GroundArrival.Facilities.Request(connection, flight.Plan.DestinationIcao);
        }

        var data = flight.Sensors;
        if (!data.Ap1Engaged) return;
        var approach = Volatile.Read(ref flight.ApproachClearance);
        var landing = Volatile.Read(ref flight.LandingClearance);
        var runway = flight.Plan.DestinationRunway;
        var conflict = approach != null && approach.Runway != runway || landing != null && landing.Runway != runway;
        if (conflict && !flight.ReportedConflict)
        {
            flight.ReportedConflict = true;
            AppendDashboardLog($"Full Flight retaining planned ILS {runway}. Simulator ATC runway differs. Matching landing clearance still required.");
        }
        if (approach?.Runway != runway) approach = null;
        if (landing?.Runway != runway) landing = null;

        if (!_completedProcedureIds.Contains(A320ProcedureLibrary.DescentPreparation.Id)
            && _procedureRunner.Definition != A320AirborneFlows.ApproachAndLanding
            && _procedureRunner.Definition != A320AirborneFlows.DescentPreparation)
            StartProcedure(A320AirborneFlows.DescentPreparation);

        var final = A320ArrivalProfile.Geometry(flight.ArrivalIls, data);
        var distance = final?.Distance ?? state.ApproachDistanceToTouchdownNm;
        if (final.HasValue)
        {
            state.ApproachDistanceToTouchdownNm = distance;
            state.ApproachDistanceSource = "planned runway threshold";
        }
        if (distance is >= 0 and <= 30 && data.Agl <= 12000)
            SetFullFlightArrivalSpeed(flight, data, ArrivalSpeedTarget(state, data.LandingWeightKg, distance.Value), now);

        if ((data.CaptainLs == 0 || data.FirstOfficerLs == 0) && now >= flight.NextLsCommand)
        {
            flight.NextLsCommand = now.AddSeconds(5);
            if (data.CaptainLs == 0) SendA320FlightCommand("1 (>L:INI_LS_CAPTAIN)");
            if (data.FirstOfficerLs == 0) SendA320FlightCommand("1 (>L:INI_LS_FO)");
        }
        if (flight.ArrivalIls == null && flight.PendingAltitude == 0) LoadFullFlightArrivalIls(flight, runway, now);
        var courseError = flight.ArrivalIls is { } knownIls
            ? Math.Abs(TaxiPosition.Turn(data.MagneticHeading, knownIls.Course)) : double.PositiveInfinity;
        var plannedFinal = GuidePlannedFinal(flight, data, flight.ArrivalIls, final, courseError, conflict, now);
        if (flight.Stage == DepartureStage.GoAround) return;
        if (flight.ArrivalIls is not { } ils)
        {
            flight.Status = $"Loading ILS {runway} from simulator navdata.";
            return;
        }
        state.FullFlightArrivalIlsReady = true;
        AdvanceDestinationEntry(flight, state, ils, now);
        // Keep landing configuration independent of a delayed METAR or tablet.
        if (_procedureRunner.Definition != A320AirborneFlows.ApproachAndLanding
            && (_completedProcedureIds.Contains(A320ProcedureLibrary.DescentPreparation.Id)
                || distance is > 0 and <= 16 && data.Agl <= 10000))
        {
            if (!flight.DestinationSubmitted)
                AppendDashboardLog("Flow 9 destination data pending. Starting landing configuration without marking Flow 9 complete.");
            StartProcedure(A320AirborneFlows.ApproachAndLanding);
        }

        var prior = Volatile.Read(ref flight.ClearedAltitude);
        var canIntercept = plannedFinal || approach != null && !conflict && (final == null || final.Value.Inbound);
        if (canIntercept && prior != null && flight.InterceptAltitude == 0 && !flight.LandingGuidanceVerified
            && A320AirborneFlows.InterceptTarget(ils.ThresholdFeet, ils.InterceptFeet,
                final?.Along ?? distance, courseError, data.Altitude, prior.Feet,
                approach?.AltitudeRestricted == true, data.GlideSlopeCaptured != 0) is int target)
        {
            flight.InterceptAltitude = target;
            flight.NextAltitudeRetry = default;
            AppendDashboardLog($"Full Flight ILS {runway}: planning {target} ft intercept at {distance:F1} NM, runway elevation {ils.ThresholdFeet} ft, FAF {ils.InterceptFeet?.ToString() ?? "unavailable"}.");
        }

        // A320 VOR autotuning can change NAV1/2 independently of the ILS.
        // Match frequency and signal on the same receiver.
        var receivers = ReadIlsReceivers(state, data, ils.FrequencyHz);
        var ilsTuned = receivers.Localizer;
        if (ilsTuned && !flight.ArrivalRadioVerified)
            AppendDashboardLog($"Full Flight verified ILS {runway} localizer at {ils.FrequencyHz / 1e6:F2} MHz. NAV1-4 {state.Nav1ActiveFrequencyMhz:F2}/{state.Nav2ActiveFrequencyMhz:F2}/{data.Nav3Mhz:F2}/{data.Nav4Mhz:F2}.");
        flight.ArrivalRadioVerified = ilsTuned;
        if (!receivers.Localizer && data.GlideSlopeCaptured == 0)
        {
            // Use the simulator receivers independently of the MCDU connection.
            // Only retune mismatched receivers and wait for actual NAV readbacks.
            if (!receivers.Tuned && now >= flight.NextRadioFallback)
            {
                flight.NextRadioFallback = now.AddSeconds(10);
                if (!TunedToIls(state.Nav1ActiveFrequencyMhz, ils.FrequencyHz))
                    SendA320FlightCommand($"{ils.FrequencyHz} (>K:NAV1_RADIO_SET_HZ)");
                if (!TunedToIls(state.Nav2ActiveFrequencyMhz, ils.FrequencyHz))
                    SendA320FlightCommand($"{ils.FrequencyHz} (>K:NAV2_RADIO_SET_HZ)");
                AppLog.Write($"Full Flight ILS {runway} target {ils.FrequencyHz} Hz, NAV1/2 {state.Nav1ActiveFrequencyMhz:F2}/{state.Nav2ActiveFrequencyMhz:F2} MHz.");
                if (flight.NextIlsTune == default) flight.NextIlsTune = now.AddSeconds(2);
            }
            if (flight.PendingAltitude == 0 && !TunedToIls(data.Nav3Mhz, ils.FrequencyHz))
                AdvanceFullFlightRadioTuning(flight, ils, now);
        }

        var signal = receivers.GlideSlope;
        // APPR arms both LOC and G/S. A separate LOC toggle could cancel capture.
        var beamDistance = final?.Along ?? distance;
        var aboveBeam = beamDistance is > 0 && ils.ThresholdFeet is int threshold
            && data.Altitude - threshold > 50 + beamDistance.Value * 318 + 100;
        if (!flight.ArrivalVectorTakesPriority
            && (final == null || final.Value.Inbound && (courseError <= 45 || flight.ArrivalVectorClearedToJoin))
            && A320AirborneFlows.CanArmIls(receivers.Tuned, receivers.Localizer, canIntercept || landing != null,
                distance, courseError, data.ApproachArmed, data.IlsCaptured)
            && data.GlideSlopeCaptured == 0
            && now >= flight.NextApproachAttempt)
        {
            flight.ApproachCommanded = true;
            flight.ApproachAttempts++;
            flight.NextApproachAttempt = now.AddSeconds(4);
            SendA320FlightCommand("1 (>L:AP7_BUTTON)");
            AppendDashboardLog($"Full Flight requested APPR for ILS {runway} at {distance:F1} NM (attempt {flight.ApproachAttempts}, LOC signal {ilsTuned}, GS signal {signal}).");
        }
        if (data.ApproachArmed && !flight.ApproachArmedVerified)
        {
            flight.ApproachArmedVerified = true;
            AppendDashboardLog($"Full Flight verified APPR for ILS {runway} at {distance:F1} NM.");
        }
        else if (!data.ApproachArmed) flight.ApproachArmedVerified = false;
        if (!flight.ArrivalVectorTakesPriority && A320AirborneFlows.CanEngageArrivalAp2(data, ilsTuned, canIntercept || landing != null)
            && now >= flight.NextSecondAutopilot)
        {
            flight.NextSecondAutopilot = now.AddSeconds(4);
            SendA320FlightCommand("1 (>L:INI_AP2_BUTTON)");
            AppendDashboardLog($"Full Flight requested AP2 for ILS {runway}. Waiting for native readback.");
        }
        if (data.Ap2Light == 1 && !flight.SecondAutopilotVerified)
        {
            flight.SecondAutopilotVerified = true;
            AppendDashboardLog($"Full Flight verified AP2 engaged for ILS {runway}.");
        }
        else if (data.Ap2Light != 1) flight.SecondAutopilotVerified = false;

        var height = state.RadioHeightFeet > 0 ? state.RadioHeightFeet : data.Agl;
        var configured = state.GearHandleDown && state.FlapsAtDetent(4) && state.GroundSpoilersArmed;
        var autoland = ilsTuned && signal && data.IlsCaptured && data.Ap1Engaged && data.Ap2Light == 1;
        if (flight.SayIntentionsSession != null && !flight.RequestedSayIntentionsLanding
            && landing == null && data.IlsCaptured && distance is > 0 and <= 12)
        {
            flight.RequestedSayIntentionsLanding = true;
            _ = RequestSayIntentionsLandingAsync(flight);
        }
        if (autoland && configured && landing?.Runway == runway && courseError <= 15 && !flight.LandingGuidanceVerified)
        {
            flight.LandingGuidanceVerified = true;
            AppendDashboardLog($"Full Flight verified ILS {runway} capture, both autopilots, landing configuration and Tower clearance.");
        }
        // LAND/FLARE may supersede LOC/G/S annunciations close to the runway.
        if (height > 350 && (!autoland || !configured || landing?.Runway != runway)) flight.LandingGuidanceVerified = false;
        if (flight.LandingGuidanceVerified && height is > 0 and <= 35 && !data.Idle)
            SendFlightThrottle(flight.Throttle.Commands(0));

        var tooLowWithoutAutoland = height is > 0 and <= 300 && distance is >= 0 and <= 2;
        var aboveGlidepathAtThreshold = height > 900 && distance is >= 0 and <= 1.2 && !data.IlsCaptured;
        if (!flight.LandingGuidanceVerified && (tooLowWithoutAutoland || aboveGlidepathAtThreshold))
        {
            BeginFullFlightGoAround(flight, $"ILS {runway} autoland did not verify (LOC {(data.LocalizerCaptured != 0)}, G/S {(data.GlideSlopeCaptured != 0)}, AP2 {(data.Ap2Light == 1)}, landing clearance {(landing != null)}, landing configuration {configured}).", now);
            return;
        }

        flight.Status = flight.LandingGuidanceVerified ? $"Autoland tracking ILS {runway}."
            : flight.ArrivalVectorTakesPriority ? $"Following ATC heading {flight.ArrivalHeading:000}."
            : data.IlsCaptured ? $"Tracking ILS {runway} LOC and G/S. Checking autoland requirements."
            : data.LocalizerCaptured != 0 ? $"Tracking ILS {runway} LOC. Waiting for G/S."
            : !ilsTuned ? (receivers.Tuned ? $"Waiting for ILS {runway} localizer signal." : $"Tuning ILS {runway}.")
            : !canIntercept && landing == null ? $"Following the planned arrival for ILS {runway}."
            : aboveBeam && !flight.ApproachCommanded ? $"Above the ILS {runway} path. Monitoring descent."
            : flight.ApproachCommanded ? $"Intercepting ILS {runway}."
            : $"Preparing to intercept ILS {runway}.";
    }

    private bool GuidePlannedFinal(FullFlightAirborne flight, A320FlightSensors data,
        A320TabletLoading.ArrivalIls? ils, A320ArrivalProfile.Final? geometry, double courseError,
        bool conflict, DateTime now)
    {
        var vector = Volatile.Read(ref flight.ArrivalVector);
        int? heading = vector?.Heading;
        flight.ArrivalVectorTakesPriority = false;
        if (!ReferenceEquals(flight.TrackedArrivalVector, vector))
        {
            flight.TrackedArrivalVector = vector;
            flight.ArrivalVectorReceived = now;
            flight.VectorDivergingSince = default;
            flight.ArrivalVectorClearedToJoin = false;
            if (vector != null)
            {
                flight.InterceptAltitude = 0;
                flight.HeadingRequested = now;
                flight.NextHeadingReport = default;
                flight.NextApproachDisarm = default;
                flight.NextApproachAttempt = default;
                flight.NextHeadingDial = flight.NextHeadingPull = flight.LastArrivalVector = default;
            }
        }
        if (vector is { Heading: int demand } && !flight.LandingGuidanceVerified)
        {
            var vectorSelected = !data.ManagedHeading && Math.Abs(TaxiPosition.Turn(data.SelectedHeading, demand)) <= 2;
            var vectorSettled = vectorSelected && Math.Abs(TaxiPosition.Turn(data.MagneticHeading, demand)) <= 6;
            var matchingApproach = !conflict && Volatile.Read(ref flight.ApproachClearance)?.Runway == flight.Plan.DestinationRunway;
            var followingIls = flight.ArrivalVectorClearedToJoin
                && (data.ApproachArmed || data.LocalizerCaptured != 0 || data.GlideSlopeCaptured != 0);
            if (matchingApproach && (followingIls || ils != null && geometry is { Inbound: true } tracked
                && (vector.LocalizerIntercept
                    ? vectorSelected && courseError <= 65 && tracked.AcceptVector(demand, ils.Course, 0, maximumAngle: 65)
                    : vectorSettled && ils.ThresholdFeet is int threshold && ils.InterceptFeet is int intercept
                        && tracked.AcceptVector(demand, ils.Course, A320ArrivalProfile.CaptureDistance(threshold, intercept) + 4))))
            {
                flight.ArrivalVectorClearedToJoin = true;
                flight.UsingFinalHeading = false;
                flight.ArrivalHeading = followingIls ? null : demand;
                return true;
            }
            flight.ArrivalVectorClearedToJoin = false;
            if (geometry is { Distance: <= 45 } finalPosition)
            {
                if (flight.VectorDivergingSince == default || finalPosition.Distance < flight.VectorStartDistance)
                {
                    flight.VectorDivergingSince = now;
                    flight.VectorStartDistance = finalPosition.Distance;
                }
                if (vectorSettled && matchingApproach
                    && now - flight.ArrivalVectorReceived >= TimeSpan.FromMinutes(2)
                    && now - flight.VectorDivergingSince >= TimeSpan.FromSeconds(45)
                    && finalPosition.Distance > flight.VectorStartDistance + 2
                    && ReferenceEquals(Interlocked.CompareExchange(ref flight.ArrivalVector, null, vector), vector))
                {
                    heading = null;
                    AppendDashboardLog("Full Flight discarding a sustained divergent vector after approach clearance and resuming the FMGS arrival.");
                }
            }
            if (heading.HasValue)
            {
                flight.ArrivalVectorTakesPriority = true;
                flight.UsingFinalHeading = false;
                flight.ArrivalHeading = demand;
                return false;
            }
        }
        var planned = false;
        if (geometry is { } final && ils?.ThresholdFeet is int elevation && ils.InterceptFeet is int fix
            && fix - elevation is >= 1200 and <= 6000)
        {
            var capture = A320ArrivalProfile.CaptureDistance(elevation, fix);
            var levelBy = capture + 4;
            if (final.CanGuide(courseError, flight.UsingFinalHeading))
            {
                planned = true;
                if (final.Missed(data.Altitude, fix, capture, data.LocalizerCaptured != 0, data.GlideSlopeCaptured != 0)
                    && !flight.LandingGuidanceVerified)
                {
                    BeginFullFlightGoAround(flight, $"Missed ILS {flight.Plan.DestinationRunway} intercept at {final.Along:F1} NM, {data.Altitude:F0} ft, lateral error {final.Cross:F1} NM.", now);
                    return false;
                }
                var desired = final.InterceptHeading(ils.Course, levelBy,
                    TaxiPosition.Turn(ils.Course, data.MagneticHeading), data.GroundSpeed);
                if (!data.ManagedHeading && (!heading.HasValue || conflict)
                    && (flight.UsingFinalHeading || final.Along <= capture || Math.Abs(final.Cross) > 0.35 || courseError > 10))
                    heading = desired;
            }
        }
        if (data.ApproachArmed || data.LocalizerCaptured != 0 || data.GlideSlopeCaptured != 0
            || planned && data.ManagedHeading && (vector == null || conflict)) heading = null;
        flight.UsingFinalHeading = planned && heading.HasValue;
        if (heading.HasValue && !flight.ArrivalHeading.HasValue)
        {
            flight.HeadingRequested = now;
            flight.NextHeadingReport = default;
        }
        flight.ArrivalHeading = heading;
        return planned;
    }

    private void TrackArrivalHeading(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (!ReferenceEquals(flight.TrackedArrivalVector, Volatile.Read(ref flight.ArrivalVector))
            || flight.ArrivalHeading is not int demand
            || !A320AirborneFlows.CanTrackArrivalHeading(data, flight.LandingGuidanceVerified, flight.ArrivalVectorTakesPriority)) return;
        if (flight.ArrivalVectorTakesPriority && data.NativeApproachButton == 1)
        {
            if (now >= flight.NextApproachDisarm)
            {
                flight.NextApproachDisarm = now.AddSeconds(4);
                SendA320FlightCommand("1 (>L:AP7_BUTTON)");
                AppendDashboardLog($"Full Flight disarming APPR to follow ATC heading {demand:000}.");
            }
            return;
        }
        var error = TaxiPosition.Turn(data.SelectedHeading, demand);
        var actual = Math.Abs(TaxiPosition.Turn(data.MagneticHeading, demand));
        var managed = data.ManagedHeadingDot == 1;
        if (now >= flight.NextHeadingReport)
        {
            flight.NextHeadingReport = now.AddSeconds(10);
            AppLog.Write($"Full Flight arrival HDG target {demand}, selected {data.SelectedHeading:F0}, actual {data.MagneticHeading:F0}, managed {managed}, bank {data.Bank:F1}.");
        }
        if (now >= flight.NextHeadingPull && (managed || actual > 12 && Math.Abs(error) <= 2
            && Math.Abs(data.Bank) < 3 && now - flight.HeadingRequested > TimeSpan.FromSeconds(5)))
        {
            flight.NextHeadingPull = now.AddSeconds(5);
            SendA320FlightCommand("1 (>L:INI_FCU_SELECTED_HEADING_BUTTON)");
        }
        if (Math.Abs(error) <= 1 || now < flight.NextHeadingDial) return;
        flight.NextHeadingDial = now.AddMilliseconds(120);
        if (now - flight.LastArrivalVector >= TimeSpan.FromSeconds(3))
        {
            flight.LastArrivalVector = now;
            SendA320FlightCommand($"{demand} (>K:HEADING_BUG_SET)");
        }
        else if (now - flight.LastArrivalVector >= TimeSpan.FromMilliseconds(350))
            SendA320FlightCommand(error > 0 ? "1 (>L:INI_HEADING_DIAL_UP_COMMAND)" : "1 (>L:INI_HEADING_DIAL_DN_COMMAND)");
    }

    private void AdvanceDestinationEntry(FullFlightAirborne flight, AircraftState state,
        A320TabletLoading.ArrivalIls ils, DateTime now)
    {
        if (flight.DestinationEntry is { IsCompleted: true } entry)
        {
            flight.DestinationEntry = null;
            flight.DestinationCancellation?.Dispose();
            flight.DestinationCancellation = null;
            flight.DestinationSubmitted = entry.Status == TaskStatus.RanToCompletion;
            if (flight.DestinationSubmitted)
            {
                flight.ArrivalMetarQnh = entry.Result.Qnh;
                AppendDashboardLog($"Full Flight PERF APPR submitted {entry.Result.Summary}. Field values require MCDU confirmation.");
            }
            else
            {
                flight.NextDestinationEntry = now.AddSeconds(15);
                AppendDashboardLog($"Full Flight PERF APPR incomplete: {entry.Exception?.GetBaseException().Message ?? "timeout"}. Retrying.");
            }
        }
        state.FullFlightDestinationSubmitted = flight.DestinationSubmitted;
        if (flight.DestinationSubmitted || flight.DestinationEntry != null || now < flight.NextDestinationEntry
            || flight.ArrivalIlsTune is { IsCompleted: false } || flight.Sensors.GlideSlopeCaptured != 0
            || flight.Sensors.Agl < 1500
            || A320TabletLoading.FromPlan(flight.Plan, verifiedSayIntentionsIfr: HasVerifiedSayIntentionsIfr(flight)) is not { } tablet) return;
        flight.DestinationCancellation = CancellationTokenSource.CreateLinkedTokenSource(flight.Cancellation.Token);
        flight.DestinationEntry = tablet.EnterDestinationAsync(flight.Plan.DestinationIcao, ils,
            state.DecisionHeightFeet, flight.DestinationCancellation.Token);
    }

    private void AdvanceFullFlightRadioTuning(FullFlightAirborne flight, A320TabletLoading.ArrivalIls ils, DateTime now)
    {
        if (flight.ArrivalIlsTune is { IsCompleted: false } || flight.DestinationEntry is { IsCompleted: false }) return;
        if (flight.ArrivalIlsTune?.Exception is { } error)
            AppLog.Write($"Full Flight RAD NAV: {error.GetBaseException().Message}");
        flight.ArrivalIlsTune = null;
        if (now < flight.NextIlsTune
            || A320TabletLoading.FromPlan(flight.Plan, verifiedSayIntentionsIfr: HasVerifiedSayIntentionsIfr(flight)) is not { } tablet) return;
        flight.NextIlsTune = now.AddSeconds(15);
        flight.ArrivalIlsTune = tablet.TuneArrivalIlsAsync(ils, flight.Cancellation.Token);
    }

    private void SetFullFlightArrivalSpeed(FullFlightAirborne flight, A320FlightSensors data, int target, DateTime now)
    {
        var ceiling = Volatile.Read(ref flight.AtcSpeedLimit);
        if (ceiling > 0)
            target = Math.Min(target, ceiling);
        if (flight.LastArrivalSpeedTarget != target)
        {
            if (data.SpeedDot == 1) SendInputEventPulse(3885804188536157629UL);
            AppLog.Write($"Full Flight selected speed target {target} kt, ATC ceiling {ceiling} kt, IAS {data.Ias:F0} kt.");
            flight.LastArrivalSpeedTarget = target;
            flight.LastApproachSpeed = now;
            SendFullFlightIndexedTarget(CopilotEvent.FullFlightSetSpeed, (uint)target, 0);
            return;
        }
        if (Math.Abs(data.SelectedSpeed - target) <= 2 || now - flight.LastApproachSpeed < TimeSpan.FromMilliseconds(250)) return;
        flight.LastApproachSpeed = now;
        SendA320FlightCommand(data.SelectedSpeed > target ? "1 (>L:INI_AIRSPEED_DIAL_DN_COMMAND)"
            : "1 (>L:INI_AIRSPEED_DIAL_UP_COMMAND)");
    }

    private void BeginFullFlightGoAround(FullFlightAirborne flight, string reason, DateTime now)
    {
        if (flight.DragOwned)
        {
            SendA320FlightCommand("0 (>K:SPOILERS_SET)");
            flight.DragOwned = false;
        }
        flight.LandingGuidanceVerified = false;
        flight.StopReason = reason;
        flight.DestinationCancellation?.Cancel();
        flight.GoAroundStartAltitude = flight.Sensors.Altitude;
        SetDepartureStage(flight, DepartureStage.GoAround, "Going around. " + reason, now);
        AppendDashboardLog(flight.Status);
        SendFlightThrottle(flight.Throttle.TakeoffCommands());
    }

    private void FlyFullFlightGoAround(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (data.OnGround != 0 || now - flight.Since > TimeSpan.FromSeconds(40))
        {
            EndFullFlightAirborne(flight.StopReason + " Go-around recovery could not be verified. Control returned.", abort: true);
            return;
        }
        flight.GoAroundClimbVerified |= data.VerticalSpeed > 400 && data.Agl > 450
            && data.Altitude >= flight.GoAroundStartAltitude + 500 && data.Ias >= 135;
        if (flight.GoAroundClimbVerified && data.ClimbDetent)
        {
            EndFullFlightAirborne(flight.StopReason + " Go-around climb and CLB thrust verified. Control returned.", abort: true);
            return;
        }
        if (now - flight.LastClimbCommand < TimeSpan.FromSeconds(1)) return;
        flight.LastClimbCommand = now;
        var levelAcceleration = !flight.GoAroundClimbVerified && data.VerticalSpeed < 400
            && now - flight.Since >= TimeSpan.FromSeconds(5) && data.Ias >= 190;
        SendFlightThrottle(levelAcceleration ? flight.Throttle.StabilizingCommands(0.45)
            : flight.GoAroundClimbVerified ? flight.Throttle.ClimbCommands() : flight.Throttle.TakeoffCommands());
    }

    private void LoadFullFlightArrivalIls(FullFlightAirborne flight, string runway, DateTime now)
    {
        if (flight.ArrivalIlsLookup is { IsCompleted: true } lookup)
        {
            flight.ArrivalIlsLookup = null;
            if (lookup.Status == TaskStatus.RanToCompletion)
            {
                flight.ArrivalIls = lookup.Result;
                return;
            }
            if (lookup.Exception is { } error) AppLog.Write($"Full Flight arrival navdata: {error.GetBaseException().Message}");
            flight.NextIlsLookup = now.AddSeconds(10);
        }
        if (flight.ArrivalIlsLookup == null && now >= flight.NextIlsLookup
            && A320TabletLoading.FromPlan(flight.Plan, verifiedSayIntentionsIfr: HasVerifiedSayIntentionsIfr(flight)) is { } tablet)
            flight.ArrivalIlsLookup = tablet.ReadArrivalIlsAsync(flight.Plan.DestinationIcao, runway, flight.Cancellation.Token);
    }

    internal static (bool Tuned, bool Localizer, bool GlideSlope) ReadIlsReceivers(
        AircraftState state, A320FlightSensors data, int frequency)
    {
        bool tuned = false, localizer = false, glide = false;
        void Observe(double mhz, bool loc, bool gs)
        {
            if (!TunedToIls(mhz, frequency)) return;
            tuned = true;
            localizer |= loc;
            glide |= loc && gs;
        }
        Observe(state.Nav1ActiveFrequencyMhz, state.Nav1HasLocalizer, state.Nav1HasGlideslope);
        Observe(state.Nav2ActiveFrequencyMhz, state.Nav2HasLocalizer, state.Nav2HasGlideslope);
        Observe(data.Nav3Mhz, data.Nav3Loc != 0, data.Nav3Gs != 0);
        Observe(data.Nav4Mhz, data.Nav4Loc != 0, data.Nav4Gs != 0);
        return (tuned, localizer, glide);
    }

    internal static bool TunedToIls(double frequencyMhz, int ilsFrequencyHz) => Math.Abs(frequencyMhz * 1000000 - ilsFrequencyHz) < 1000;

    internal static int ArrivalSpeedTarget(AircraftState state, double landingWeightKg, double distance)
    {
        if (state.FlapsAtDetent(4)) return landingWeightKg is >= 42000 and <= 85000
            ? (int)Math.Round(TaxiPosition.Clamp(138 * Math.Sqrt(landingWeightKg / 65000), 128, 156)) : 145;
        if (state.FlapsAtDetent(3)) return state.EffectiveApproachFlapsFullSpeedKnots - 8;
        if (state.FlapsAtDetent(2)) return state.GearHandleDown ? state.EffectiveApproachFlaps3SpeedKnots - 8
            : Math.Min(state.EffectiveApproachFlaps3SpeedKnots, state.ApproachGearSpeedKnots) - 5;
        if (state.FlapsAtDetent(1)) return state.EffectiveApproachFlaps2SpeedKnots - 8;
        return distance <= 20 ? state.EffectiveApproachFlaps1SpeedKnots - 10 : 220;
    }

    private void RollOutFullFlightLanding(FullFlightAirborne flight, A320FlightSensors data, DateTime now)
    {
        if (data.OnGround == 0) return;
        if (!flight.TouchdownVerified)
        {
            flight.TouchdownVerified = true;
            flight.ControlsOwned = true;
            flight.Status = "Touchdown verified. Decelerating for the runway exit.";
            AppendDashboardLog($"Full Flight verified touchdown at {data.GroundSpeed:F0} kt.");
        }
        DriveArrivalGround(flight, data, now);
    }
}
