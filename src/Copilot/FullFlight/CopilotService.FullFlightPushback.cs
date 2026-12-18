using System.Runtime.InteropServices;
using Microsoft.FlightSimulator.SimConnect;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.Diagnostics;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Gsx;
using Msfs2024Ai.Copilot.Procedures;
using Msfs2024Ai.Copilot.SimBrief;
using System.Net.WebSockets;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private A320PushbackSession? _fullFlightPushback;
    private readonly GsxPushbackAudio _gsxPushbackAudio = new();
    private string? _fullFlightPushbackStartStatus;
    private A320PushbackSession? _frozenGsxTugPosition;

    private bool CanRecoverAttachedGsxTug(AircraftState state, DateTime now) =>
        UseGsxForFullFlightPushback(state)
        && (!_gsx.Snapshot.RemoteControlActive || _gsx.Snapshot.OwnsRemoteControl)
        && HasFullFlightIfr(state)
        && _frozenGsxTugPosition is { } position && now - position.StartedUtc >= TimeSpan.FromSeconds(3)
        && position.DisplacementMeters(state) <= 0.5
        && (A320PushbackSession.IsFrozenGsxTugAtStand(state)
            || A320PushbackSession.IsFrozenGsxTugAtStand(state, atEndOfPushback: true) && GsxWaitingForEngineStart());

    private bool GsxWaitingForEngineStart() =>
        _completedProcedureIds.Contains(A320ProcedureLibrary.ApuStartAndPushback.Id)
        && GsxPromptPolicy.RequiresGoodEngineStartMenu(_gsxFileReader?.ReadTooltip() ?? Array.Empty<string>());

    private async Task RecoverAttachedGsxTugAsync(ImportedFlightPlan plan, CancellationTokenSource import)
    {
        var state = _state!;
        var tablet = A320TabletLoading.FromPlan(plan);
        if (FullFlightSession.PlanBlocker(plan, state, DateTime.UtcNow) is { } blocker)
        {
            StopFullFlight(blocker);
            return;
        }
        var taxiFuelKg = A320NativeSimBrief.PlannedKilograms(plan.TaxiFuel, plan.Units) ?? 0;
        // GSX can reset the boarding status once the tug takes over. The boarded total remains available.
        if (tablet == null || !tablet.IsLoaded(state, taxiFuelKg) || !A320NativeSimBrief.MatchesTabletAirports(state, plan)
            || !A320NativeSimBrief.ReceiptMatches(plan) || (!QuickDepartActive && state.GsxBoardedTotal != plan.PassengerCount))
        {
            StopFullFlight("Could not verify the SimBrief load and passenger count for the attached GSX tug.");
            return;
        }

        try
        {
            var atEnd = GsxWaitingForEngineStart();
            if (!await tablet.VerifyAttachedTugClearanceAsync(import.Token, atEnd))
            {
                if (!import.IsCancellationRequested)
                    StopFullFlight("Could not verify the existing ATC pushback approval for the attached GSX tug.");
                return;
            }
            if (import.IsCancellationRequested || !ReferenceEquals(_fullFlightImport, import)) return;
            var now = DateTime.UtcNow;
            if (FullFlightLiveBlocker(now, resumeAttachedTug: true) != null || _state is not { } current
                || !CanRecoverAttachedGsxTug(current, now) || atEnd != GsxWaitingForEngineStart()
                || !_gsx.ClaimRemoteControl(now))
            {
                StopFullFlight("Could not resume the attached GSX tug. Control returned.");
                return;
            }

            _fullFlight.AcceptPlan(plan);
            _fullFlight.Stop("Resuming attached GSX tug.");
            ActivateSimBriefFlightPlan(plan);
            _completedProcedureIds.Add(A320ProcedureLibrary.PowerUpAndInitialSetup.Id);
            _completedProcedureIds.Add(A320ProcedureLibrary.FlightComputerAndPreFlight.Id);
            _completedProcedureIds.Add(A320ProcedureLibrary.ApuStartAndPushback.Id);
            SaveProcedureSession();
            _fullFlightPushback = new A320PushbackSession(useGsx: true, current, now)
            {
                EngineStartDeferred = true,
                MovementStartedUtc = atEnd ? now : (DateTime?)null,
                GsxEndOfPushbackObserved = atEnd,
                GsxEngineStartConfirmationPending = atEnd,
                Status = atEnd ? "Resuming after GSX pushback with the parking brake set."
                    : "Resuming the attached GSX tug. Engine start held until pushback is complete."
            };
            if (!atEnd) RequestPushbackLayout(_fullFlightPushback);
            if (!QuickDepartActive) _gsx.SetBoardingCompletedThisFlight(true);
            _gsx.SetDepartureRequestedThisFlight(true);
            ObserveFullFlightGsxPushbackStatus(_gsxFileReader?.ReadTooltip() ?? Array.Empty<string>());
            _gsx.OpenMenu();
            AppendDashboardLog(_fullFlightPushback.Status);
            UpdateDashboard();
        }
        catch (Exception ex) when (ex is WebSocketException or COMException)
        {
            AppLog.Write($"Full Flight attached tug recovery failed: {ex}");
            StopFullFlight("Could not communicate with MSFS to resume the attached GSX tug.");
        }
    }

    private bool UseGsxForFullFlightPushback(AircraftState state) =>
        _settings.EnableGsxIntegration && _gsxInstallation != null && _gsx.Snapshot.CouatlStarted
        && state.GsxDepartureState is not (2 or 3);

    private bool CanResumeParkedGsxPushback(AircraftState state) =>
        UseGsxForFullFlightPushback(state) && state.GsxDepartureState is 4 or 5
        && state.GsxBypassPin && !state.GsxPushbackFrozen
        && state.ParkingBrakeSet && Math.Abs(state.GroundSpeedKnots) <= 0.5;

    private string? FullFlightPushbackStartBlocker(AircraftState state, DateTime now)
    {
        var liveBlocker = FullFlightLiveBlocker(now);
        if (liveBlocker != null) return liveBlocker;
        if (_automation.HasPendingActions || _pendingAircraftVerifications.HasPendingVerifications)
            return "Waiting for departure commands to finish before pushback.";
        if (!CanFinishFullFlightPushback(state) || !state.EngineModeNormal
            || state.A320Engine1MasterOn || state.A320Engine2MasterOn)
            return "Waiting for the parked departure configuration, engine mode NORM and both engine masters OFF.";
        if (IsFullFlightBoardingPending(includeScheduled: false))
            return "Waiting for GSX boarding and baggage loading to finish.";
        if (state.NativePushbackAttached || state.NativePushbackWaiting)
            return "MSFS already has a pushback tug attached or waiting.";
        var useGsx = UseGsxForFullFlightPushback(state);
        // GSX state 1 means departure can be requested, even if its pin indication was retained.
        if (state.GsxPushbackFrozen || !CanResumeParkedGsxPushback(state)
            && (state.GsxDepartureState is 4 or 5 || state.GsxBypassPin && !(useGsx && state.GsxDepartureState == 1)))
            return "GSX reports an active tug or bypass pin.";
        if (useGsx)
            return _gsx.Snapshot.RemoteControlActive && !_gsx.Snapshot.OwnsRemoteControl
                ? "GSX remote control is owned by another add-on." : null;
        return state.NativePushbackAvailable ? null : "MSFS pushback is unavailable at this stand.";
    }

    private void RequestPushbackLayout(A320PushbackSession push)
    {
        if (Connection is not { } connection || _fullFlight.Plan is not { } plan) return;
        try { push.Facilities.Request(connection, plan.OriginIcao); }
        catch (COMException ex) { AppLog.Write($"Pushback layout unavailable: {ex.Message}"); }
    }

    private void ContinueFullFlightIntoPushback(AircraftState state)
    {
        var now = DateTime.UtcNow;
        _fullFlightPushbackStartStatus = FullFlightPushbackStartBlocker(state, now);
        if (_fullFlightPushbackStartStatus != null) return;

        if (_completedProcedureIds.Add(A320ProcedureLibrary.ApuStartAndPushback.Id))
            SaveProcedureSession();
        var push = new A320PushbackSession(UseGsxForFullFlightPushback(state), state, now);
        _fullFlightPushback = push;
        RequestPushbackLayout(push);
        ClearFullFlightDeparturePreparation();
        try
        {
            if (push.UseGsx && state.SayIntentionsAtcActive)
                _gsxPushbackAudio.Mute(now);
            if (CanResumeParkedGsxPushback(state))
            {
                if (!_gsx.ClaimRemoteControl(now))
                {
                    EndFullFlightPushback("Could not resume the GSX tug. Control returned.", abort: true);
                    return;
                }
                push.EngineStartDeferred = true;
                _gsx.SetDepartureRequestedThisFlight(true);
                _gsx.OpenMenu();
                AppendDashboardLog("Full Flight resumed the attached GSX tug with engine start held until the push is complete.");
            }
            else if (push.UseGsx)
            {
                if (!BeginGsxAction(GsxDepartureAction.PrepareForDeparture))
                {
                    EndFullFlightPushback("GSX could not start departure preparation. Control returned.", abort: true);
                    return;
                }
                _gsx.SetDepartureRequestedThisFlight(true);
            }
            else
                SendFullFlightPushbackEvent(CopilotEvent.ToggleNativePushback);
            if (!push.EngineStartDeferred)
                AppendDashboardLog(push.UseGsx ? "Full Flight requested GSX pushback." : "Full Flight requested MSFS pushback.");
            UpdateFullFlightControls();
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight pushback request failed: {ex}");
            EndFullFlightPushback("Pushback request failed. Control returned.", abort: true);
        }
    }

    private void AdvanceFullFlightPushback(AircraftState state, DateTime now)
    {
        if (!A320PushbackSession.IsFrozenGsxTugAtStand(state, atEndOfPushback: true))
            _frozenGsxTugPosition = null;
        else if (_frozenGsxTugPosition == null || _frozenGsxTugPosition.DisplacementMeters(state) > 0.5)
            _frozenGsxTugPosition = new A320PushbackSession(useGsx: true, state, now);

        if (_fullFlightPushback is not { } push) return;
        if (push.UseGsx && state.SayIntentionsAtcActive)
            _gsxPushbackAudio.Mute(now);
        else
            _gsxPushbackAudio.Dispose();
        if (!state.IsA320NeoV2 || !state.OnGround || !state.BeaconOn || !state.RequiredDoorsClosed
            || state.ForwardTaxiDetected && state.GroundSpeedKnots > 1 && (!push.UseGsx || !state.GsxPushbackFrozen)
            || !BothEnginesStartStabilized(state) && (!state.ApuAvailable || !state.ApuBleedOn || state.ExternalPowerOn))
        {
            EndFullFlightPushback("Aircraft conditions changed during pushback. Control returned.", abort: true);
            return;
        }
        var engineStartComplete = push.EngineFlowStarted && BothEnginesStartStabilized(state) && state.EngineModeNormal
            && _procedureRunner.Definition == A320ProcedureLibrary.EngineStartSequence
            && _procedureRunner.Status == ProcedureStatus.Completed;
        if (engineStartComplete)
            push.EngineStartCompletedUtc ??= now;
        if (push.TimedOut(now))
        {
            if (push.UseGsx)
                AppLog.Write($"Full Flight GSX timeout: state {state.GsxDepartureState}, tug frozen {state.GsxPushbackFrozen}, pin {state.GsxBypassPin}, route selected {push.RouteSelected}, brake set {state.ParkingBrakeSet}, brake-release request {push.GsxBrakeReleaseRequested}, moved {push.DisplacementMeters(state):F1} m, menu {_gsx.Snapshot.CurrentMenu.Title}.");
            EndFullFlightPushback(engineStartComplete ? "GSX or MSFS did not verify tug clearance. Control returned."
                : "Pushback or engine start did not progress. Control returned.", abort: true);
            return;
        }
        try
        {
            if (push.UseGsx && TryFallbackFromIdleGsx(push, state, now)) return;
            push.PlanLane(_fullFlight.Plan?.OriginRunway ?? "");
            var stationary = push.IsStopped(state, now);
            if (push.UseGsx)
                AdvanceFullFlightGsxTug(push, state, now, stationary);
            else
                AdvanceFullFlightNativeTug(push, state, now);
            if (_fullFlightPushback != push) return;
            if (push.GsxEndOfPushbackObserved && !push.EngineFlowStarted && state.ParkingBrakeSet)
                push.Status = stationary ? "Parking brake verified. Starting engines."
                    : "Parking brake verified. Checking that the aircraft is stationary.";

            if (!push.MovementStartedUtc.HasValue && push.IsMovementConfirmed(state))
            {
                push.MovementStartedUtc = now;
                AppendDashboardLog("Full Flight verified pushback movement.");
            }
            if (!push.EngineFlowStarted && push.CanStartEngines(state, stationary))
            {
                push.EngineFlowStarted = true;
                AppendDashboardLog("Full Flight starting Flow 4.");
                StartProcedure(A320ProcedureLibrary.EngineStartSequence);
            }
            var stopped = push.TugClear(state) && stationary;
            if (stopped)
            {
                if (!SetFullFlightPushbackBrake(push, state, true, now)) return;
                push.Status = state.ParkingBrakeSet ? "Pushback complete. Finishing engine start." : "Verifying the parking brake is set.";
            }
            else if (engineStartComplete)
                push.Status = "Engines stabilized. Waiting for the tug and ground crew to clear.";
            if (push.EngineFlowStarted)
                AdvanceFullFlightEngineStart(push, state, now);
            if (_fullFlightPushback == push && stopped && state.ParkingBrakeSet && engineStartComplete)
                EndFullFlightPushback("Pushback and engine start complete. Parking brake set.", abort: false);
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight pushback or engine command failed: {ex}");
            EndFullFlightPushback("A pushback or engine-start command failed. Control returned.", abort: true);
        }
    }

    private bool TryFallbackFromIdleGsx(A320PushbackSession push, AircraftState state, DateTime now)
    {
        var gsx = _gsx.Snapshot;
        if (push.BrakeReleaseIssued || push.RouteSelected || gsx.DepartureRequestAccepted
            || gsx.PendingAction.HasValue || gsx.AwaitingChoiceAcknowledgement
            || state.GsxDepartureState is 4 or 5 || state.GsxBypassPin || state.GsxPushbackFrozen
            || state.NativePushbackAttached || state.NativePushbackWaiting
            || !state.NativePushbackAvailable || !state.ParkingBrakeSet
            || Math.Abs(state.GroundSpeedKnots) > 0.5)
            return false;
        _gsx.SetDepartureRequestedThisFlight(false);
        ReleaseGsxRemoteControl();
        _fullFlightPushback = new A320PushbackSession(useGsx: false, state, now);
        RequestPushbackLayout(_fullFlightPushback);
        SendFullFlightPushbackEvent(CopilotEvent.ToggleNativePushback);
        AppendDashboardLog("GSX did not accept the departure request. Full Flight requested MSFS pushback.");
        return true;
    }

    private void AdvanceFullFlightNativeTug(A320PushbackSession push, AircraftState state, DateTime now)
    {
        if (!state.NativePushbackAttached) return;
        if (!push.TugAttached)
        {
            push.TugAttached = true;
            AppendDashboardLog("Full Flight verified the MSFS tug is attached.");
        }
        if (push.ShouldReleaseBrake(state))
        {
            SetFullFlightPushbackBrake(push, state, false, now);
            return;
        }
        if (push.RequiresStop(state, now) && !push.StopRequested)
        {
            push.StopRequested = true;
            push.StopRequestedUtc = now;
            SendFullFlightPushbackEvent(CopilotEvent.ToggleNativePushback);
            push.Status = "Waiting for the MSFS tug to detach.";
        }
        else if (push.StopRequested && now - push.StopRequestedUtc >= TimeSpan.FromSeconds(20))
            EndFullFlightPushback("The MSFS tug did not detach after the stop request. Control returned.", abort: true);
    }

    private void AdvanceFullFlightGsxTug(A320PushbackSession push, AircraftState state, DateTime now, bool stationary)
    {
        if (!_gsx.Snapshot.CouatlStarted)
        {
            EndFullFlightPushback("GSX stopped responding during departure. Control returned.", abort: true);
            return;
        }
        var gsx = _gsx.Snapshot;
        var responsePending = (gsx.MenuOpen && !GsxPromptPolicy.IsRootServicesMenu(gsx.CurrentMenu))
            || gsx.PendingChoice || gsx.AwaitingChoiceAcknowledgement;
        if (push.ShouldSetGsxBrake(state, stationary))
        {
            if (!SetFullFlightPushbackBrake(push, state, true, now)) return;
            if (!push.MovementStartedUtc.HasValue)
                push.Status = state.ParkingBrakeSet ? "Parking brake set. Waiting for GSX to resume pushback."
                    : "GSX requested that the parking brake be set.";
        }
        var recoverBrake = push.ShouldRecoverMissingBrakePrompt(state, now, responsePending);
        if (recoverBrake)
            AppendDashboardLog("GSX tug locked at the stand for 20 seconds after direction selection without a brake prompt. Releasing parking brake.");
        if ((recoverBrake || push.ShouldReleaseBrake(state, responsePending))
            && !SetFullFlightPushbackBrake(push, state, false, now))
            return;
        if (push.MovementStartedUtc.HasValue && stationary
            && (push.GsxBrakeSetRequested || push.GsxEngineStartConfirmationPending))
        {
            if (!push.GsxEndOfPushbackObserved)
                AppendDashboardLog("Full Flight verified GSX pushback stopped at the end of the route.");
            push.GsxEndOfPushbackObserved = true;
            if (!SetFullFlightPushbackBrake(push, state, true, now)) return;
        }
        if (push.GsxEngineStartConfirmationPending && !push.GsxEngineStartMenuRefreshed
            && state.ParkingBrakeSet && BothEnginesStartStabilized(state))
        {
            push.GsxEngineStartMenuRefreshed = true;
            if (!TryAutoConfirmGsxGoodEngineStart()) _gsx.OpenMenu();
        }
        if (push.RequiresStop(state, now) && !push.StopRequested && !responsePending
            && now - push.StopRequestedUtc >= TimeSpan.FromSeconds(4))
        {
            push.StopRequestedUtc = now;
            _gsx.OpenMenu();
            push.Status = "Requesting the GSX end-of-pushback stop.";
        }
    }

    private void ObserveFullFlightGsxPushbackStatus(IReadOnlyList<string> notifications)
    {
        if (_fullFlightPushback is not { UseGsx: true } push) return;
        if (!push.EngineStartDeferred && notifications.Any(GsxPromptPolicy.DefersEngineStartUntilPushbackEnds))
        {
            push.EngineStartDeferred = true;
            push.Status = "GSX requires engine start after pushback and parking brake set.";
            AppendDashboardLog(push.Status);
        }
        if (notifications.Any(GsxPromptPolicy.RequestsParkingBrakeSet))
            push.ObserveGsxBrakeInstruction(set: true);
        else if (!push.MovementStartedUtc.HasValue && notifications.Any(GsxPromptPolicy.RequestsParkingBrakeRelease))
            push.ObserveGsxBrakeInstruction(set: false);
        if (push.MovementStartedUtc.HasValue && GsxPromptPolicy.RequiresGoodEngineStartMenu(notifications))
            push.GsxEngineStartConfirmationPending = true;
        if (push.GsxEndOfPushbackObserved && notifications.Any(GsxPromptPolicy.ConfirmsGroundCrewClear))
            push.GsxGroundCrewClear = true;
    }

    private bool TryAnswerFullFlightGsxPushbackPrompt()
    {
        if (_fullFlightPushback is not { UseGsx: true } push || _state is not { } state) return false;
        var gsx = _gsx.Snapshot;
        if (!gsx.MenuOpen || !gsx.OwnsRemoteControl || gsx.PendingChoice || gsx.AwaitingChoiceAcknowledgement)
            return false;
        var menu = gsx.CurrentMenu;
        ObserveFullFlightGsxPushbackStatus(new[] { menu.Title });
        if (push.GsxEngineStartConfirmationPending && GsxPromptPolicy.IsWaitingForEngineStart(menu))
            return true;
        var choice = GsxPromptPolicy.FindAttachPushbackTugConfirmation(menu)
            ?? GsxPromptPolicy.FindFullFlightDepartureHandler(menu);
        if (choice == null && !push.StopRequested)
            choice = GsxPromptPolicy.FindKeepPushbackAction(menu);
        if (choice == null && !push.BrakeReleaseIssued && state.ParkingBrakeSet)
            choice = GsxPromptPolicy.FindFullFlightDeicingReply(menu);
        if (choice == null && state.ParkingBrakeSet && !push.MovementStartedUtc.HasValue
            && (Math.Abs(state.GroundSpeedKnots) <= 0.5 || A320PushbackSession.IsFrozenGsxTugAtStand(state)))
            choice = GsxPromptPolicy.FindContinuePushbackAction(menu);
        if (choice == null && !push.RouteSelected && !push.DirectionMenuRequested && !push.BrakeReleaseIssued
            && !push.MovementStartedUtc.HasValue && state.ParkingBrakeSet && state.GsxBypassPin)
        {
            choice = GsxPromptPolicy.FindPushbackDirectionAction(menu);
            if (choice.HasValue) push.DirectionMenuRequested = true;
        }
        if (choice == null && !push.StopRequested && push.StopRequestedUtc != default
            && push.RequiresStop(state, DateTime.UtcNow) && !GsxPromptPolicy.IsWaitingForEngineStart(menu))
        {
            choice = GsxPromptPolicy.FindFullFlightStopPushback(menu);
            if (choice.HasValue) push.StopRequested = true;
        }
        if (choice == null && !push.RouteSelected && state.ParkingBrakeSet
            && GsxPromptPolicy.IsPushbackDirectionMenu(menu))
        {
            if (_sayIntentionsRuntime.PushbackTargetHeadingDegrees is double heading
                && DateTime.UtcNow - _sayIntentionsRuntime.PushbackTargetCapturedUtc <= TimeSpan.FromMinutes(30))
                choice = GsxPushbackDirectionCoordinator.FindChoice(menu, state.MagneticHeadingDegrees, heading);
            else
            {
                push.PlanLane(_fullFlight.Plan?.OriginRunway ?? "");
                if (push.Lane is { } lane)
                {
                    choice = GsxPushbackDirectionCoordinator.FindChoice(menu, push.StandHeading, lane.Heading);
                    AppLog.Write($"Full Flight pushback: stand {push.StandHeading:F0} true, taxiway toward {_fullFlight.Plan?.OriginRunway} {lane.Heading:F0} true, GSX match {choice.HasValue}.");
                }
                choice ??= GsxPromptPolicy.FindFullFlightPushbackRoute(menu);
            }
            if (choice.HasValue)
            {
                push.RouteSelectedUtc = DateTime.UtcNow;
                push.StraightGsxRoute = GsxPromptPolicy.IsStraightPushback(menu.Choices[choice.Value]);
            }
        }
        if (choice == null) return false;
        _gsx.SendAutomatedMenuChoice(choice.Value);
        AppendDashboardLog($"Full Flight answered GSX: {menu.Title} — {menu.Choices[choice.Value]}.");
        return true;
    }

    private void AdvanceFullFlightEngineStart(A320PushbackSession push, AircraftState state, DateTime now)
    {
        var step = _procedureRunner.CurrentStep;
        if (_procedureRunner.Definition != A320ProcedureLibrary.EngineStartSequence || _procedureRunner.Status == ProcedureStatus.Failed)
        {
            EndFullFlightPushback("Engine-start flow stopped. Control returned.", abort: true);
            return;
        }
        if (step == null || _procedureRunner.Status == ProcedureStatus.Completed) return;
        if (push.EngineStepId == step.Id)
        {
            if (now - push.EngineStepStartedUtc >= TimeSpan.FromSeconds(120))
                EndFullFlightPushback($"No verified progress at {step.Label}. Control returned.", abort: true);
            return;
        }
        push.EngineStepId = step.Id;
        push.EngineStepStartedUtc = now;
        push.Status = step.Label;

        var command = step.Id switch
        {
            "captain-engine-mode-start" when !state.EngineModeIgnStart => "2 (>L:INI_IGNITION_KNOB)",
            "captain-engine-two" when state.EngineModeIgnStart && !state.A320Engine2MasterOn =>
                "1 (>L:INI_MIXTURE_RATIO2_HANDLE)",
            "captain-engine-one" when state.EngineModeIgnStart && state.Engine2StartStabilized && !state.A320Engine1MasterOn =>
                "1 (>L:INI_MIXTURE_RATIO1_HANDLE)",
            "captain-engine-mode-normal" when BothEnginesStartStabilized(state) && !state.EngineModeNormal =>
                "1 (>L:INI_IGNITION_KNOB)",
            _ => null
        };
        if (command == null) return;
        SendMobiFlightCommand($"MF.SimVars.Set.{command}");
        SendMobiFlightCommand("MF.DummyCmd");
        AppendDashboardLog($"Full Flight commanded {step.Label}; waiting for aircraft readback.");
    }

    private bool SetFullFlightPushbackBrake(A320PushbackSession push, AircraftState state, bool set, DateTime now)
    {
        if (push.TryScheduleBrakeCommand(set, state.ParkingBrakeSet, now, out var expired))
        {
            SendFullFlightPushbackEvent(CopilotEvent.SetPushbackParkingBrake, set ? 1u : 0u);
            push.Status = set ? "Verifying the parking brake is set." : "Verifying the parking brake is released for the tug.";
            AppendDashboardLog($"Full Flight commanded parking brake {(set ? "SET" : "RELEASE")} and is waiting for readback.");
        }
        if (expired)
            EndFullFlightPushback($"Could not verify parking brake {(set ? "set" : "release")}. Control returned.", abort: true);
        return !expired;
    }

    private void SendFullFlightPushbackEvent(CopilotEvent command, uint value = 0) =>
        Connection!.TransmitClientEvent(
            SimConnect.SIMCONNECT_OBJECT_ID_USER, command, value, Priority.Highest,
            SIMCONNECT_EVENT_FLAG.GROUPID_IS_PRIORITY);

    private void EndFullFlightPushback(string activity, bool abort)
    {
        var push = _fullFlightPushback;
        if (push == null) return;
        _fullFlightPushback = null;
        _gsxPushbackAudio.Dispose();
        if (abort && push.EngineFlowStarted)
            _procedureRunner.Pause();
        try
        {
            if (abort && !push.UseGsx && !push.StopRequested && Connection != null
                && _state is { IsA320NeoV2: true, OnGround: true }
                && (_state.NativePushbackAttached || _state.NativePushbackWaiting))
                SendFullFlightPushbackEvent(CopilotEvent.ToggleNativePushback);
            if (push.UseGsx)
            {
                _gsx.CancelPendingAction();
                _gsx.CancelGoodEngineStartPrompt();
                ReleaseGsxRemoteControl();
            }
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight could not release pushback control: {ex}");
        }
        _fullFlight.Stop(activity);
        AppendDashboardLog($"Full Flight — {activity}");
        if (!abort && _fullFlight.Plan is { } plan)
            BeginFullFlightTaxi(plan);
        UpdateFullFlightControls();
        UpdateProcedureActionButtons();
    }
}
