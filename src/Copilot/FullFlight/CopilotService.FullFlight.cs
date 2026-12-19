using Microsoft.FlightSimulator.SimConnect;
using Msfs2024Ai.Copilot.AircraftAdapters.IniBuildsA320;
using Msfs2024Ai.Copilot.Diagnostics;
using Msfs2024Ai.Copilot.FullFlight;
using Msfs2024Ai.Copilot.Gsx;
using Msfs2024Ai.Copilot.Procedures;
using Msfs2024Ai.Copilot.SimBrief;
using Msfs2024Ai.Copilot.Settings;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Msfs2024Ai.Copilot;

internal sealed partial class CopilotService
{
    private static readonly TimeSpan FullFlightTelemetryTimeout = TimeSpan.FromSeconds(5);
    private readonly FullFlightSession _fullFlight = new();
    private CancellationTokenSource? _fullFlightImport;
    private bool _fullFlightRecoveringTug;
    private CancellationTokenSource? _fullFlightDeparture;
    private string? _fullFlightDepartureAction;
    private DateTime _departureAtcRetryUtc;
    private string? _fullFlightVerifiedAtcStep;
    private DateTime? _fullFlightInstrumentCommandUtc;
    private string? _fullFlightMcduCommand;
    private DateTime _fullFlightMcduCommandUtc;
    private bool _fullFlightOfpRefreshStarted;
    private DateTime _nextFullFlightOfpRefresh;
    private int _fullFlightOfpAttempts;
    private bool _fullFlightNativeImportVerified;
    private A320TabletLoading? _fullFlightTabletLoad;
    private DateTime? _fullFlightTabletCommandCompletedUtc;
    private bool _fullFlightTabletVerified;
    private double? _fullFlightPreviousGsxPassengerCount;
    private bool _fullFlightMcduPreparationStarted;
    private bool _fullFlightMcduPrepared;
    private (ImportedFlightPlan Plan, A320TabletLoading.TakeoffPerformance Performance)? _fullFlightDeparturePerformance;
    private string _fullFlightMcduStatus = "Checking the aircraft's SimBrief import.";
    private string? _fullFlightBuiltInAtcStatus;
    private bool _fullFlightEquipmentRequested;
    private bool _fullFlightEquipmentVerified;
    private string? _fullFlightEquipmentStatus;
    private DateTime _lastLiveAircraftFrameUtc;
    private CheckBox? _quickDepartToggle, _fastSetupToggle;
    private bool QuickDepartActive => _settings.FullFlightQuickDepart &&
        (_fullFlight.IsActive || _fullFlightDeparture != null || _fullFlightPushback != null);
    private Button? _fullFlightStartButton;
    private Button? _fullFlightPauseButton;
    private Button? _fullFlightCancelButton;
    private Label? _fullFlightStatusLabel;
    private Label? _fullFlightPlanLabel;

    private Control BuildFullFlightControls()
    {
        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 4, 0, 0)
        };
        _fullFlightStartButton = new Button { AutoSize = true, Text = "Start Full Flight preview" };
        _fullFlightPauseButton = new Button { AutoSize = true, Text = "Pause" };
        _fullFlightCancelButton = new Button { AutoSize = true, Text = "Return control" };
        _fullFlightStatusLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(620, 0),
            Margin = new Padding(8, 6, 0, 0)
        };
        _fullFlightPlanLabel = new Label
        {
            AutoSize = true,
            MaximumSize = new System.Drawing.Size(960, 0),
            Margin = new Padding(4, 3, 0, 0)
        };
        _fullFlightStartButton.Click += async (_, _) => await StartFullFlightAsync();
        _fullFlightPauseButton.Click += (_, _) =>
        {
            _fullFlight.TogglePause(DateTime.UtcNow);
            UpdateFullFlightControls();
        };
        _fullFlightCancelButton.Click += (_, _) =>
        {
            if (_fullFlightAirborne != null) EndFullFlightAirborne("Control returned to the pilot.", abort: true);
            else StopFullFlight("Cancelled. Control returned.");
        };
        panel.Controls.Add(_fullFlightStartButton);
        _quickDepartToggle = new CheckBox
        {
            AutoSize = true, Text = "Quick Depart", Checked = _settings.FullFlightQuickDepart,
            Margin = new Padding(8, 6, 8, 0),
            AccessibleDescription = "Skip GSX passenger and baggage boarding. Keep the SimBrief payload and GSX pushback."
        };
        _fastSetupToggle = new CheckBox
        {
            AutoSize = true, Text = "Fast Setup", Visible = _quickDepartToggle.Checked,
            Checked = _settings.FullFlightFastSetup, Margin = new Padding(0, 6, 8, 0),
            AccessibleDescription = "Skip simulated fire tests and continue preflight during APU startup."
        };
        _fastSetupToggle.CheckedChanged += (_, _) =>
        {
            _settings.FullFlightFastSetup = _fastSetupToggle.Checked;
            SettingsStore.Save(_settings);
        };
        _quickDepartToggle.CheckedChanged += (_, _) =>
        {
            _settings.FullFlightQuickDepart = _quickDepartToggle.Checked;
            _fastSetupToggle.Visible = _quickDepartToggle.Checked;
            SettingsStore.Save(_settings);
        };
        panel.Controls.Add(_quickDepartToggle);
        panel.Controls.Add(_fastSetupToggle);
        panel.Controls.Add(_fullFlightPauseButton);
        panel.Controls.Add(_fullFlightCancelButton);
        panel.Controls.Add(_fullFlightStatusLabel);
        panel.SetFlowBreak(_fullFlightStatusLabel, true);
        panel.Controls.Add(_fullFlightPlanLabel);
        UpdateFullFlightControls();
        return panel;
    }

    private string? FullFlightLiveBlocker(DateTime now, bool resumeAttachedTug = false)
    {
        if (_replayActive) return "Stop flight replay first.";
        if (Connection == null || _state == null || now - _lastLiveAircraftFrameUtc >= FullFlightTelemetryTimeout)
            return "Waiting for live aircraft telemetry.";
        if (!_state.IsA320NeoV2) return "Load the iniBuilds A320neo V2.";
        if (!_mobiFlightSession.AdapterReady || !_mobiFlightSession.RuntimeReady
            || !_nativeRuntime.AirbusNativeStateReady)
            return "Waiting for native A320 telemetry from MobiFlight.";
        var gsx = _gsx.Snapshot;
        if (gsx.PendingAction.HasValue || gsx.PendingChoice || gsx.AwaitingChoiceAcknowledgement)
            return "Finish the active GSX action first.";
        return resumeAttachedTug && (CanRecoverAttachedGsxTug(_state, now) || CanResumeFullFlightTaxi(_state, now)
            || CanStartFullFlightTakeoff(_state, now) || CanResumeFullFlightAirborne(_state, now))
            ? null : FullFlightSession.DepartureBlocker(_state);
    }

    private string? FullFlightStartBlocker(DateTime now)
    {
        if (!SimBriefConfigured) return "Set a SimBrief Pilot ID or username in Integrations.";
        if (_simBriefImportInProgress) return "Wait for the current SimBrief import.";
        var reclaimTakeoff = _state != null && CanStartFullFlightTakeoff(_state, now)
            && _completedProcedureIds.Contains(A320ProcedureLibrary.BeforeTakeoff.Id)
            && (_procedureRunner.Definition == A320ProcedureLibrary.TakeoffAndClimb && _procedureRunner.CurrentStepIndex <= 2
                || _pendingAutomaticTakeoffFlow && !IsProcedureActive(_procedureRunner.Status));
        if (_fullFlightDeparture != null || _fullFlightPushback != null || _fullFlightTaxi != null || _fullFlightAirborne != null
            || IsProcedureActive(_procedureRunner.Status) && !reclaimTakeoff || _pendingGsxEngineStartProcedure != null
            || _pendingAutomaticBeforeTakeoffFlow || _pendingAutomaticTakeoffFlow && !reclaimTakeoff
            || _automation.HasPendingActions || _pendingFireTest != null
            || _pendingAircraftVerifications.HasPendingVerifications)
            return "Finish or cancel active First Officer automation.";
        return FullFlightLiveBlocker(now, resumeAttachedTug: true);
    }

    private async Task StartFullFlightAsync()
    {
        var started = DateTime.UtcNow;
        if (_fullFlight.IsActive || FullFlightStartBlocker(started) != null) return;
        if (_procedureSession.ActiveFlightPlan is { } airbornePlan && CanResumeFullFlightAirborne(_state!, started))
        {
            BeginFullFlightAirborneResume(airbornePlan);
            return;
        }
        if (_procedureSession.ActiveFlightPlan is { } departurePlan && CanStartFullFlightTakeoff(_state!, started))
        {
            _pendingAutomaticTakeoffFlow = false;
            if (_procedureRunner.Definition == A320ProcedureLibrary.TakeoffAndClimb && IsProcedureActive(_procedureRunner.Status))
                _procedureRunner.Cancel();
            BeginFullFlightTakeoff(departurePlan);
            return;
        }
        if (_procedureSession.ActiveFlightPlan is { } taxiPlan && CanResumeFullFlightTaxi(_state!, started))
        {
            BeginFullFlightTaxi(taxiPlan);
            return;
        }
        var recoverTug = CanRecoverAttachedGsxTug(_state!, started);

        using var import = new CancellationTokenSource();
        _fullFlightImport = import;
        _fullFlightRecoveringTug = recoverTug;
        _fullFlightMcduCommand = null;
        _fullFlightOfpRefreshStarted = false;
        _nextFullFlightOfpRefresh = default;
        _fullFlightOfpAttempts = 0;
        _fullFlightNativeImportVerified = false;
        _fullFlightTabletLoad = null;
        _fullFlightTabletCommandCompletedUtc = null;
        _fullFlightTabletVerified = false;
        _fullFlightMcduPreparationStarted = false;
        _fullFlightMcduPrepared = false;
        _fullFlightDeparturePerformance = null;
        _fullFlightMcduStatus = "Checking the aircraft's SimBrief import.";
        _fullFlight.Begin(_settings.FullFlightQuickDepart, _settings.FullFlightFastSetup);
        if (_fullFlight.FastSetup)
            AppendDashboardLog("Fast Setup skips simulated fire tests and continues preflight during APU startup.");
        if (QuickDepartActive)
            AppendDashboardLog("Quick Depart: skipping GSX passenger and baggage boarding. Using the instant SimBrief load.");
        UpdateDashboard();
        try
        {
            var plan = await new SimBriefClient().FetchLatestAsync(
                _settings.SimBriefPilotId, _settings.SimBriefUsername, import.Token);
            if (import.IsCancellationRequested || !ReferenceEquals(_fullFlightImport, import))
                return;

            var now = DateTime.UtcNow;
            if (recoverTug)
            {
                await RecoverAttachedGsxTugAsync(plan, import);
                return;
            }

            var blocker = FullFlightLiveBlocker(now) ?? FullFlightSession.PlanBlocker(plan, _state!, now);
            if (blocker != null)
            {
                StopFullFlight(blocker);
                return;
            }

            if (!QuickDepartActive && _settings.EnableGsxIntegration && _state!.GsxBoardedTotal == plan.PassengerCount
                && (_state.GsxBoardingServiceCompleted || _state.GsxBoardingState == 1
                    && _gsxFileReader?.ReadTooltip().Any(GsxPromptPolicy.RequestsBoardingDoorClosure) == true)
                && _procedureSession.ActiveFlightPlan?.GeneratedUtc == plan.GeneratedUtc
                && A320NativeSimBrief.MatchesTabletAirports(_state, plan) && A320NativeSimBrief.ReceiptMatches(plan))
            {
                _gsx.SetBoardingCompletedThisFlight(true);
                AppendDashboardLog("Full Flight retained verified GSX boarding for the same flight plan.");
            }
            if (_completedProcedureIds.Contains(A320ProcedureLibrary.AfterStartAndTaxi.Id))
            {
                _completedProcedureIds.Clear();
                _procedureSession.DepartureTaxi = null;
                _taxiClearanceReceived = _takeoffClearanceReceived = false;
                SaveProcedureSession();
            }
            ActivateSimBriefFlightPlan(plan);
            UpdateSimBriefStatus();
            _fullFlight.AcceptPlan(plan);
            AppendDashboardLog($"Full Flight preview imported {plan.RouteLabel} {plan.FlightNumber}.".Trim());
            UpdateFullFlightControls();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException
            or IOException or ArgumentException or InvalidOperationException)
        {
            if (import.IsCancellationRequested) return;
            AppLog.Write($"Full Flight SimBrief import failed: {ex}");
            StopFullFlight("SimBrief import failed. Check your account and latest flight plan.");
        }
        finally
        {
            if (ReferenceEquals(_fullFlightImport, import))
            {
                _fullFlightImport = null;
                _fullFlightRecoveringTug = false;
            }
        }
    }

    private void CheckFullFlightAvailability(DateTime now)
    {
        if (!_fullFlight.IsActive) return;
        var blocker = FullFlightLiveBlocker(now, resumeAttachedTug: _fullFlightRecoveringTug);
        if (blocker != null) StopFullFlight($"Full Flight stopped. {blocker} Control returned.");
    }

    private void UpdateFullFlightFromAircraft(DateTime now)
    {
        CheckFullFlightAvailability(now);
        if (!_fullFlight.IsActive || _fullFlight.Plan == null || _fullFlight.IsPaused) return;
        var blocker = FullFlightSession.PlanBlocker(_fullFlight.Plan, _state!, now);
        if (blocker != null)
        {
            StopFullFlight($"Full Flight stopped. {blocker} Control returned.");
            return;
        }

        var previousActivity = _fullFlight.Activity;
        var step = _fullFlight.Update(_state!, now);
        CompleteFullFlightPowerUp();
        if (!_fullFlight.IsActive)
        {
            ReleaseFullFlightFireTest();
            _pendingAircraftVerifications.Reset();
            AppendDashboardLog($"Full Flight preview — {_fullFlight.Activity}");
            if (_fullFlight.Completed && _fullFlight.Plan != null)
            {
                _fullFlightDeparture = new CancellationTokenSource();
                _fullFlightDepartureAction = null;
                _fullFlightVerifiedAtcStep = null;
                _departureAtcRetryUtc = default;
                _fullFlightBuiltInAtcStatus = null;
                _fullFlightPushbackStartStatus = null;
                _fullFlightEquipmentRequested = false;
                _fullFlightEquipmentVerified = false;
                _fullFlightEquipmentStatus = null;
                _fullFlightInstrumentCommandUtc = null;
                StartProcedure(A320ProcedureLibrary.FlightComputerAndPreFlight);
            }
            return;
        }
        try
        {
            if (step?.FuelPumpIndex is int pumpIndex)
            {
                SendMobiFlightCommand($"MF.SimVars.Set.{A320FuelPumpProfile.BuildToggleCommand(pumpIndex)}");
                SendMobiFlightCommand("MF.DummyCmd");
            }
            else if (step?.Command is string command)
                ExecuteCommand(command, fromFullFlight: true);
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight A320 command failed for {step?.Label}: {ex}");
            StopFullFlight($"Command failed for {step?.Label}. Control returned.");
            return;
        }

        if (_fullFlight.Activity != previousActivity)
            AppendDashboardLog($"Full Flight preview — {_fullFlight.Activity}");
    }

    private void CompleteFullFlightPowerUp()
    {
        var flow = A320ProcedureLibrary.PowerUpAndInitialSetup;
        if (_state == null || _completedProcedureIds.Contains(flow.Id)
            || !A320ParkedDeparture.PowerUpVerified(_state, _fullFlight.FastSetup))
            return;
        _completedProcedureIds.Add(flow.Id);
        SaveProcedureSession();
        AppendDashboardLog($"{flow.Name} completed by Full Flight.");
        PublishEfbState(force: true);
    }

    private void ReleaseFullFlightFireTest()
    {
        var test = _pendingFireTest;
        if (test == null) return;
        _pendingFireTest = null;
        if (Connection == null || test.ReleaseSent) return;
        try
        {
            SetFireTestPressed(test.System, test.InputEventHash, false);
        }
        catch (COMException ex)
        {
            AppLog.Write($"Could not release Full Flight fire test: {ex}");
            AppendDashboardLog("Check that the cockpit fire-test button is released.");
        }
    }

    private void StopFullFlight(string activity, bool releaseFireTest = true)
    {
        if (_fullFlightAirborne != null)
        {
            EndFullFlightAirborne(activity, abort: true);
            return;
        }
        if (_fullFlightTaxi != null)
        {
            EndFullFlightTaxi(activity, abort: true);
            return;
        }
        if (_fullFlightPushback != null)
        {
            EndFullFlightPushback(activity, abort: true);
            return;
        }
        if (_fullFlightDeparture != null)
        {
            EndFullFlightDeparture(activity, pauseProcedure: true);
            return;
        }
        if (!_fullFlight.IsActive) return;
        _fullFlightImport?.Cancel();
        _fullFlight.Stop(activity);
        if (releaseFireTest) ReleaseFullFlightFireTest();
        _pendingAircraftVerifications.Reset();
        AppendDashboardLog($"Full Flight preview — {activity}");
        UpdateFullFlightControls();
        UpdateProcedureActionButtons();
    }

    private void AdvanceFullFlightDeparture(AircraftState state)
    {
        if (_fullFlightDeparture == null) return;
        if (!state.IsA320NeoV2 || !state.OnGround || !(Math.Abs(state.GroundSpeedKnots) <= 0.5)
            || !state.ParkingBrakeSet || !state.EnginesOff || state.Engine1StarterActive || state.Engine2StarterActive)
        {
            EndFullFlightDeparture("Parked conditions changed. Control returned.", pauseProcedure: true);
            return;
        }

        var flow = _procedureRunner.Definition;
        if (_procedureRunner.Status == ProcedureStatus.Completed)
        {
            if (flow == A320ProcedureLibrary.FlightComputerAndPreFlight)
            {
                _fullFlightDepartureAction = null;
                StartProcedure(A320ProcedureLibrary.ApuStartAndPushback);
            }
            else if (flow == A320ProcedureLibrary.ApuStartAndPushback)
                ContinueFullFlightIntoPushback(state);
            return;
        }
        if (_procedureRunner.Status == ProcedureStatus.Failed)
        {
            EndFullFlightDeparture("Departure flow needs attention. Control returned.");
            return;
        }
        if (_procedureRunner.Status != ProcedureStatus.WaitingForManualAction) return;

        var step = _procedureRunner.CurrentStep;
        if (step == null) return;
        try
        {
            if (step.Id == "captain-fd-qnh")
            {
                AdvanceFullFlightInstruments(state);
                return;
            }
            if (step.Id == "captain-displays")
            {
                if (A320ParkedDeparture.DepartureDisplaysVerified(state))
                    _procedureRunner.ConfirmManualStep(state);
                return;
            }
            if (IsFullFlightMcduCheckpoint(step.Id))
            {
                if (_fullFlightMcduPrepared && _fullFlight.Plan is { } plan
                    && A320NativeSimBrief.MatchesTabletAirports(state, plan))
                    _procedureRunner.ConfirmManualStep(state);
                else
                    AdvanceFullFlightMcduImport(state, DateTime.UtcNow);
                return;
            }
            if (step.Id == "captain-pushback-clearance" && state.RequiredDoorsClosed
                && A320ParkedDeparture.HasPushbackPower(state) && !IsFullFlightBoardingPending()
                && !PrepareFullFlightEquipment())
                return;
            if (step.Id == _fullFlightDepartureAction) return;
            switch (step.Id)
            {
                case "captain-apu-bleed" when _fullFlight.FastSetup && state.ApuAvailable:
                    _fullFlightDepartureAction = step.Id;
                    SetApuBleed(true);
                    break;
                case "captain-external-power-off" when state.ApuAvailable && state.ApuGeneratorSwitchOn
                    && (!_fullFlight.FastSetup || state.ApuBleedOn)
                    && !IsFullFlightBoardingPending():
                    _fullFlightDepartureAction = step.Id;
                    SetExternalPower(false);
                    break;
                case "captain-beacon" when state.RequiredDoorsClosed && A320ParkedDeparture.HasPushbackPower(state)
                    && !IsFullFlightBoardingPending() && PrepareFullFlightEquipment():
                    _fullFlightDepartureAction = step.Id;
                    SetBeacon(true);
                    break;
                case "captain-ifr-clearance" when state.SayIntentionsAtcActive:
                case "captain-pushback-clearance" when state.SayIntentionsAtcActive
                    && FullFlightPushbackClearanceBlocker(state) == null:
                    if (_sayIntentionsHandoffInProgress || _pendingSayIntentionsAtcStepId != null) break;
                    if (DateTime.UtcNow < _departureAtcRetryUtc || _fullFlightVerifiedAtcStep == step.Id) break;
                    _fullFlightDepartureAction = step.Id;
                    _ = HandleConfirmButtonAsync();
                    break;
                case "captain-ifr-clearance" when _fullFlightMcduPrepared:
                case "captain-pushback-clearance" when FullFlightPushbackClearanceBlocker(state) == null:
                    _fullFlightDepartureAction = step.Id;
                    _fullFlightBuiltInAtcStatus = step.Id == "captain-ifr-clearance"
                        ? "Requesting IFR clearance from built-in ATC."
                        : "Requesting pushback clearance from built-in ATC.";
                    _ = RequestFullFlightBuiltInAtcAsync(step.Id, _fullFlightDeparture);
                    break;
            }
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight departure action failed for {step.Id}: {ex}");
            EndFullFlightDeparture($"Command failed for {step.Label}. Control returned.", pauseProcedure: true);
        }
    }

    private void AdvanceFullFlightInstruments(AircraftState state)
    {
        if (A320ParkedDeparture.DepartureInstrumentsVerified(state))
        {
            AppendDashboardLog($"Full Flight verified both flight directors and QNH {state.CaptainAltimeterHpa:F0} hPa.");
            _procedureRunner.ConfirmManualStep(state);
            return;
        }
        if (_fullFlightInstrumentCommandUtc.HasValue
            || !A320ParkedDeparture.TryGetDepartureQnh(state, out var qnh))
            return;

        _fullFlightInstrumentCommandUtc = DateTime.UtcNow;
        if (!state.A320CaptainFlightDirectorOn) ExecuteDocumentedPreset("INI320_EFIS_FD1_PUSH");
        if (!state.A320FirstOfficerFlightDirectorOn) ExecuteDocumentedPreset("INI320_EFIS_FD2_FO");
        if (state.CaptainAltimeterStandard || state.FirstOfficerAltimeterStandard)
            SendMobiFlightCommand("MF.SimVars.Set.(>K:BAROMETRIC)");
        if (!A320ParkedDeparture.QnhVerified(state.CaptainAltimeterHpa, state.CaptainAltimeterStandard, qnh))
            SetFullFlightAltimeter(1, qnh);
        if (!A320ParkedDeparture.QnhVerified(state.FirstOfficerAltimeterHpa, state.FirstOfficerAltimeterStandard, qnh))
            SetFullFlightAltimeter(2, qnh);
        SendMobiFlightCommand("MF.DummyCmd");
        AppendDashboardLog($"Full Flight setting the flight directors and departure QNH {qnh} hPa.");
    }

    private void SetFullFlightAltimeter(uint index, int qnh)
    {
        Connection!.TransmitClientEvent_EX1(
            SimConnect.SIMCONNECT_OBJECT_ID_USER, CopilotEvent.SetAltimeterPressure,
            Priority.Highest, SIMCONNECT_EVENT_FLAG.GROUPID_IS_PRIORITY,
            (uint)(qnh * 16), index, 0, 0, 0);
    }

    private static bool IsFullFlightMcduCheckpoint(string? stepId) =>
        stepId?.StartsWith("mcdu-", StringComparison.Ordinal) == true;

    private void AdvanceFullFlightMcduImport(AircraftState state, DateTime now)
    {
        var plan = _fullFlight.Plan;
        if (plan == null) return;
        if (_fullFlightOfpRefreshStarted) return;
        var airportsMatch = A320NativeSimBrief.MatchesTabletAirports(state, plan);
        if (!_fullFlightNativeImportVerified && airportsMatch && A320NativeSimBrief.ReceiptMatches(plan))
        {
            _fullFlightNativeImportVerified = true;
            state.A320NativeSimBriefInitVerified = true;
            AppendDashboardLog($"Verified iniBuilds INIT A and tablet OFP for {plan.RouteLabel} {plan.FlightNumber}.".Trim());
        }
        if (_fullFlightNativeImportVerified && airportsMatch)
        {
            AdvanceFullFlightTabletLoad(state, plan, now);
            return;
        }

        const string initRequest = A320NativeSimBrief.InitRequest;
        var requested = _fullFlightMcduCommand == initRequest;
        if (A320NativeSimBrief.ShouldRefreshTablet(state, plan, requested, now - _fullFlightMcduCommandUtc))
        {
            if (now < _nextFullFlightOfpRefresh || _fullFlightDeparture is not { } departure) return;
            if (A320TabletLoading.FromPlan(plan) is not { } tablet)
            {
                _fullFlightMcduStatus = "SimBrief passenger, payload or fuel data is invalid for this aircraft.";
                return;
            }
            _fullFlightOfpRefreshStarted = true;
            _fullFlightOfpAttempts++;
            _fullFlightMcduStatus = $"Refreshing {plan.RouteLabel} on the aircraft tablet (attempt {_fullFlightOfpAttempts}).";
            AppendDashboardLog($"Full Flight {_fullFlightMcduStatus} Airports match: {airportsMatch}, FMGS error: {state.A320SimBriefError}.");
            _ = RefreshFullFlightOfpAsync(tablet, plan, departure);
            return;
        }
        if (requested)
        {
            _fullFlightMcduStatus = "Waiting for the aircraft's SimBrief OFP and route receipt.";
            return;
        }
        if (state.A320McduLoadingSubsystem != 0)
        {
            _fullFlightMcduStatus = "Waiting for the aircraft's FMGC to finish loading.";
            return;
        }
        var command = A320NativeSimBrief.NextInitCommand(state);
        if (command == null)
        {
            _fullFlightMcduStatus = "Waiting for the captain's MCDU menu or FMGC screen.";
            return;
        }
        if (command == _fullFlightMcduCommand)
        {
            _fullFlightMcduStatus = now - _fullFlightMcduCommandUtc >= TimeSpan.FromSeconds(8)
                ? "The captain's MCDU did not acknowledge the page change."
                : "Waiting for the captain's MCDU page readback.";
            return;
        }

        _fullFlightMcduCommand = command;
        _fullFlightMcduCommandUtc = now;
        if (ExecuteDocumentedPreset(command))
            SendMobiFlightCommand("MF.DummyCmd");
        _fullFlightMcduStatus = command == initRequest
            ? "Requesting SimBrief through the captain's MCDU."
            : "Opening the captain's MCDU INIT page.";
    }

    private async Task RefreshFullFlightOfpAsync(A320TabletLoading tablet, ImportedFlightPlan plan,
        CancellationTokenSource departure)
    {
        try
        {
            await tablet.VerifyOrRefreshOfpAsync(plan, departure.Token);
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            _fullFlightNativeImportVerified = true;
            AppendDashboardLog($"Full Flight verified the current tablet OFP for {plan.RouteLabel} {plan.FlightNumber}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException)
        {
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            AppLog.Write($"Full Flight tablet OFP refresh failed: {ex}");
            var delay = Math.Min(60, 5 * Math.Min(_fullFlightOfpAttempts, 12));
            _nextFullFlightOfpRefresh = DateTime.UtcNow.AddSeconds(delay);
            var reason = ex is InvalidOperationException ? ex.Message : "Tablet OFP connection interrupted.";
            _fullFlightMcduStatus = $"{reason} Retrying automatically in {delay} seconds.";
            AppendDashboardLog(_fullFlightMcduStatus);
        }
        finally
        {
            if (ReferenceEquals(_fullFlightDeparture, departure)) _fullFlightOfpRefreshStarted = false;
        }
    }

    private void AdvanceFullFlightTabletLoad(AircraftState state, ImportedFlightPlan plan, DateTime now)
    {
        if (_fullFlightTabletLoad == null)
        {
            if (IsFullFlightBoardingPending(includeScheduled: false))
            {
                _fullFlightMcduStatus = "INIT A verified. Waiting for GSX boarding to finish before applying tablet load.";
                return;
            }
            if (A320TabletLoading.FromPlan(plan) is not { } load)
            {
                _fullFlightMcduStatus = "INIT A verified. The SimBrief plan needs valid passenger, payload and fuel data.";
                return;
            }
            _fullFlightTabletLoad = load;
            _fullFlightMcduStatus = "Importing and checking the load on the iniBuilds Payload page.";
            _ = ApplyFullFlightTabletLoadAsync(load, _fullFlightDeparture!);
        }
        if (_fullFlightTabletCommandCompletedUtc is not DateTime sent || _fullFlightMcduPreparationStarted) return;

        if (!_fullFlightTabletVerified)
        {
            if (!_fullFlightTabletLoad.IsLoaded(state))
            {
                _fullFlightMcduStatus = (now - sent <= TimeSpan.FromSeconds(25)
                    ? "Waiting for the aircraft's loaded weight and fuel readback."
                    : "The aircraft did not reach the SimBrief payload and fuel targets.")
                    + $" {_fullFlightTabletLoad.DescribeWeights(state)}";
                return;
            }
            _fullFlightTabletVerified = true;
            AppendDashboardLog($"Full Flight verified {plan.PassengerCount} passengers on the tablet and aircraft load. {_fullFlightTabletLoad.DescribeWeights(state)}");
        }

        if (IsFullFlightBoardingPending())
        {
            _fullFlightMcduStatus = "Aircraft load verified. Waiting for GSX boarding before final MCDU checks.";
            if (!IsFullFlightBoardingPending(includeScheduled: false) && plan.PassengerCount is int passengers)
                RequestFullFlightBoarding(state, passengers);
            return;
        }

        RestoreFullFlightGsxPassengerCount();
        if (!QuickDepartActive && _settings.EnableGsxIntegration && _gsxInstallation != null
            && (state.GsxBoardingServiceCompleted || _gsx.Snapshot.BoardingCompletedThisFlight && state.GsxBoardedTotal > 0)
            && state.GsxBoardedTotal != plan.PassengerCount)
        {
            _fullFlightMcduStatus = $"GSX boarded {state.GsxBoardedTotal:F0} passengers. The SimBrief tablet load calls for {plan.PassengerCount}.";
            return;
        }

        _fullFlightMcduPreparationStarted = true;
        _fullFlightMcduStatus = "Aircraft load verified. Sending the planned runways and procedures to the FMGS.";
        _ = PrepareFullFlightMcduAsync(_fullFlightTabletLoad, plan, state.SayIntentionsAtcActive, _fullFlightDeparture!);
    }

    private void RequestFullFlightBoarding(AircraftState state, int passengers)
    {
        var gsx = _gsx.Snapshot;
        if (gsx.RemoteControlActive && !gsx.OwnsRemoteControl)
        {
            _fullFlightMcduStatus = "Waiting for the other add-on to release GSX remote control.";
            return;
        }
        if (state.GsxPassengerCount != passengers)
        {
            _fullFlightMcduStatus = $"Waiting for GSX to read the {passengers} passengers verified on the tablet.";
            _fullFlightPreviousGsxPassengerCount ??= state.GsxPassengerCount;
            SetGsxValue(Definition.GsxPassengerCount, passengers);
            return;
        }
        if (BeginGsxAction(GsxDepartureAction.Boarding))
            _gsx.SetBoardingRequestedThisFlight(true);
    }

    private void RestoreFullFlightGsxPassengerCount()
    {
        if (_fullFlightPreviousGsxPassengerCount is not double previous) return;
        _fullFlightPreviousGsxPassengerCount = null;
        if (_state is not { } state
            || state.GsxPassengerCount != _fullFlight.Plan?.PassengerCount && state.GsxPassengerCount != previous)
            return;
        try
        {
            SetGsxValue(Definition.GsxPassengerCount, previous);
        }
        catch (COMException ex)
        {
            AppLog.Write($"Full Flight could not restore the GSX passenger count: {ex}");
        }
    }

    private async Task ApplyFullFlightTabletLoadAsync(A320TabletLoading load, CancellationTokenSource departure)
    {
        try
        {
            await load.ApplyAsync(departure.Token);
            if (ReferenceEquals(_fullFlightDeparture, departure))
                _fullFlightTabletCommandCompletedUtc = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException or ArgumentException)
        {
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            AppLog.Write($"Full Flight A320 tablet load failed: {ex}");
            _fullFlightMcduStatus = ex is OperationCanceledException
                ? "The iniBuilds tablet load request timed out."
                : ex is InvalidOperationException ? ex.Message : "Could not communicate with the iniBuilds tablet.";
        }
    }

    private async Task PrepareFullFlightMcduAsync(A320TabletLoading tablet, ImportedFlightPlan plan,
        bool sayIntentionsActive, CancellationTokenSource departure)
    {
        try
        {
            var token = departure.Token;
            var arrival = await tablet.PrepareRouteAsync(plan, !sayIntentionsActive, token);
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            AppendDashboardLog(sayIntentionsActive
                ? "Full Flight verified the active FMGS route."
                : "Full Flight verified the active FMGS route and filed it with built-in ATC.");
            AppendDashboardLog($"Full Flight verified FMGS arrival at {plan.DestinationIcao}: {arrival}.");
            _fullFlightMcduStatus = "FMGS route verified. Entering INIT B and calculating takeoff performance.";
            var weights = await tablet.ReadDepartureWeightsAsync(plan, token);
            AppendDashboardLog($"Full Flight verified live departure weights. ZFW {weights.ZeroFuelKg:N0} kg, estimated takeoff {weights.TakeoffKg:N0} kg.");
            await tablet.PrepareWeightsAsync(plan, weights.ZeroFuelKg, weights.TakeoffKg, token);
            var result = await tablet.StageTakeoffAsync(plan, weights.TakeoffKg, token);
            await tablet.ConfirmTakeoffAsync(plan.OriginRunway, result, token);
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            _fullFlightDeparturePerformance = (plan, result);
            AppendDashboardLog($"Full Flight verified INIT B and confirmed MCDU takeoff data for runway {plan.OriginRunway}: {result.Summary}.");
            _fullFlightMcduStatus = "FMGS route, INIT B and takeoff data confirmed.";
            _fullFlightMcduPrepared = true;
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException or ArgumentException)
        {
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            AppLog.Write($"Full Flight A320 MCDU preparation failed: {ex}");
            _fullFlightMcduStatus = "Aircraft load verified. " + (ex is InvalidOperationException
                ? ex.Message : "The iniBuilds departure setup could not be verified.");
        }
    }

    private void ApplyFullFlightMcduReadback(AircraftState state)
    {
        state.A320NativeSimBriefInitVerified = state.IsA320NeoV2 && _fullFlightNativeImportVerified
            && _fullFlight.Plan is { } plan && A320NativeSimBrief.MatchesTabletAirports(state, plan);
    }

    private async Task RequestFullFlightBuiltInAtcAsync(string stepId, CancellationTokenSource departure)
    {
        try
        {
            await _fullFlightTabletLoad!.RequestBuiltInAtcAsync(stepId == "captain-pushback-clearance", departure.Token);
            if (!ReferenceEquals(_fullFlightDeparture, departure) || _state == null
                || _procedureRunner.CurrentStep?.Id != stepId) return;
            _fullFlightVerifiedAtcStep = stepId;
            _fullFlightBuiltInAtcStatus = null;
            AppendDashboardLog(stepId == "captain-ifr-clearance"
                ? "Full Flight verified built-in IFR clearance."
                : "Full Flight verified built-in pushback clearance.");
            _procedureRunner.ConfirmManualStep(_state);
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException or ArgumentException)
        {
            if (!ReferenceEquals(_fullFlightDeparture, departure) || _procedureRunner.CurrentStep?.Id != stepId) return;
            AppLog.Write($"Full Flight built-in ATC {stepId} failed: {ex}");
            _fullFlightBuiltInAtcStatus = ex is InvalidOperationException ? ex.Message
                : "Built-in ATC has not verified clearance.";
        }
    }

    private bool PrepareFullFlightEquipment()
    {
        if (_fullFlightEquipmentVerified) return true;
        if (!_fullFlightEquipmentRequested && _fullFlightTabletLoad != null && _fullFlightDeparture != null)
        {
            _fullFlightEquipmentRequested = true;
            _fullFlightEquipmentStatus = "Disconnecting the GPU and removing chocks.";
            _ = ReleaseFullFlightEquipmentAsync(_fullFlightTabletLoad, _fullFlightDeparture);
        }
        return false;
    }

    private async Task ReleaseFullFlightEquipmentAsync(A320TabletLoading tablet, CancellationTokenSource departure)
    {
        try
        {
            await tablet.ReleaseGroundEquipmentAsync(departure.Token);
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            _fullFlightEquipmentVerified = true;
            _fullFlightEquipmentStatus = null;
            AppendDashboardLog("Full Flight verified GPU and chocks clear.");
        }
        catch (Exception ex) when (ex is HttpRequestException or WebSocketException or OperationCanceledException
            or IOException or InvalidOperationException or ArgumentException)
        {
            if (!ReferenceEquals(_fullFlightDeparture, departure)) return;
            AppLog.Write($"Full Flight ground equipment release failed: {ex}");
            _fullFlightEquipmentStatus = "The aircraft did not verify GPU and chocks clear.";
        }
    }

    private bool IsFullFlightBoardingPending(bool includeScheduled = true)
    {
        if (!_settings.EnableGsxIntegration || _gsxInstallation == null) return false;
        // GSX still reports boarding in progress while the baggage loaders finish.
        if (_state?.GsxBoardingState is 4 or 5) return true;
        // An external GSX service already in progress must clear the stand.
        if (QuickDepartActive) return _gsx.Snapshot.PendingAction == GsxDepartureAction.Boarding;
        if (_state?.GsxBoardingServiceCompleted == true)
        {
            _gsx.SetBoardingCompletedThisFlight(true);
            return false;
        }
        var status = GetGsxLiveState();
        var runtime = _gsx.Snapshot;
        return !runtime.BoardingCompletedThisFlight
            && (runtime.BoardingRequestedThisFlight || status.BoardingInProgress
                || includeScheduled && runtime.CouatlStarted && _settings.GsxAutomaticallyRequestBoarding);
    }

    private bool TryAnswerFullFlightGsxBoardingPrompt()
    {
        if (_fullFlightDeparture == null || !_settings.EnableGsxIntegration) return false;
        var gsx = _gsx.Snapshot;
        if (!gsx.MenuOpen || gsx.PendingChoice || !gsx.OwnsRemoteControl
            || !gsx.BoardingRequestedThisFlight && !GetGsxLiveState().BoardingInProgress)
            return false;

        var choice = GsxPromptPolicy.FindFullFlightBoardingReply(gsx.CurrentMenu);
        if (!choice.HasValue) return false;
        var label = gsx.CurrentMenu.Choices[choice.Value];
        SubmitLiveGsxChoice(choice.Value, label, null);
        AppendDashboardLog($"Full Flight answered GSX: {gsx.CurrentMenu.Title} — {label}.");
        return true;
    }

    private string? FullFlightPushbackClearanceBlocker(AircraftState state)
    {
        if (IsFullFlightBoardingPending()) return "Waiting for GSX boarding completion.";
        if (!state.RequiredDoorsClosed) return "Close the cabin and cargo doors before requesting pushback clearance.";
        if (!A320ParkedDeparture.HasPushbackPower(state)) return "Waiting for verified APU electrical power and bleed.";
        if (!_fullFlightEquipmentVerified) return _fullFlightEquipmentStatus ?? "Waiting for GPU and chocks to be removed.";
        if (!state.BeaconOn) return "Switch on the beacon before requesting pushback clearance.";
        return null;
    }

    private bool CanFinishFullFlightPushback(AircraftState state) =>
        _fullFlightTabletVerified && _fullFlightMcduPrepared && _fullFlightEquipmentVerified
        && _fullFlightVerifiedAtcStep == "captain-pushback-clearance"
        && _completedProcedureIds.Contains(A320ProcedureLibrary.FlightComputerAndPreFlight.Id)
        && A320ParkedDeparture.ReadyForPushback(state) && !IsFullFlightBoardingPending();

    private bool ClearFullFlightDeparturePreparation()
    {
        var departure = _fullFlightDeparture;
        if (departure == null) return false;
        RestoreFullFlightGsxPassengerCount();
        _fullFlightDeparture = null;
        _fullFlightPushbackStartStatus = null;
        departure.Cancel();
        departure.Dispose();
        CancelPendingSayIntentionsAtcRequest();
        return true;
    }

    private void EndFullFlightDeparture(string activity, bool pauseProcedure = false)
    {
        if (!ClearFullFlightDeparturePreparation()) return;
        if (pauseProcedure)
        {
            _automation.DiscardQueuedCommands();
            _procedureRunner.Pause();
        }
        _fullFlight.Stop(activity);
        AppendDashboardLog($"Full Flight preview — {activity}");
        UpdateFullFlightControls();
        UpdateProcedureActionButtons();
    }

    private void UpdateFullFlightControls()
    {
        if (_fullFlightStartButton == null) return;
        var active = _fullFlight.IsActive || _fullFlightDeparture != null || _fullFlightPushback != null
            || _fullFlightTaxi != null || _fullFlightAirborne != null;
        var blocker = active ? null : FullFlightStartBlocker(DateTime.UtcNow);
        _quickDepartToggle!.Enabled = !active;
        _fastSetupToggle!.Enabled = !active;
        _fullFlightStartButton.Enabled = !active && blocker == null;
        _fullFlightPauseButton!.Enabled = _fullFlight.IsActive && _fullFlight.Plan != null;
        _fullFlightPauseButton.Text = _fullFlight.IsPaused ? "Resume" : "Pause";
        _fullFlightCancelButton!.Enabled = active;
        var activity = _fullFlight.IsPaused ? $"Paused — {_fullFlight.Activity}" : _fullFlight.Activity;
        if (_fullFlightAirborne != null) activity = _fullFlightAirborne.Status;
        else if (_fullFlightTaxi != null) activity = _fullFlightTaxi.Status;
        else if (_fullFlightPushback != null) activity = _fullFlightPushback.Status;
        else if (_fullFlightDeparture != null && _fullFlightPushbackStartStatus != null)
            activity = _fullFlightPushbackStartStatus;
        else if (_fullFlightDeparture != null && _procedureRunner.CurrentStep is { } step && _state != null)
            activity = step.Id switch
            {
                "captain-external-power-off" when IsFullFlightBoardingPending() => "Waiting for GSX boarding completion.",
                "captain-external-power-off" when !_state.ApuGeneratorSwitchOn => "Waiting for the APU generator switch to be on.",
                "captain-beacon" or "captain-pushback-clearance" => FullFlightPushbackClearanceBlocker(_state)
                    ?? _fullFlightBuiltInAtcStatus ?? step.Label,
                "captain-ifr-clearance" => _fullFlightBuiltInAtcStatus ?? step.Label,
                "captain-fd-qnh" when !A320ParkedDeparture.TryGetDepartureQnh(_state, out _) => "Waiting for simulator departure QNH.",
                "captain-fd-qnh" when _fullFlightInstrumentCommandUtc is DateTime sent
                    && DateTime.UtcNow - sent >= TimeSpan.FromSeconds(15) => "Aircraft has not verified both flight directors and QNH.",
                _ when IsFullFlightMcduCheckpoint(step.Id) => _fullFlightMcduStatus,
                _ => step.Label
            };
        _fullFlightStatusLabel!.Text = blocker == null ? activity : $"{activity}  {blocker}";
        var plan = _fullFlight.Plan;
        _fullFlightPlanLabel!.Visible = plan != null;
        if (plan != null)
        {
            _fullFlightPlanLabel.Text =
                $"{plan.FlightNumber}  {plan.OriginIcao} {plan.OriginRunway} → {plan.DestinationIcao} {plan.DestinationRunway}  "
                + $"{plan.CruiseAltitudeFeet:N0} ft  |  {plan.Route}"
                + (_fullFlightDeparture != null
                    ? $"\nSID {ValueOrUnknown(plan.SidIdentifier)} · STAR {ValueOrUnknown(plan.StarIdentifier)} · "
                      + $"CI {plan.CostIndex?.ToString() ?? "—"} · V1/VR/V2 "
                      + $"{plan.TakeoffV1Knots?.ToString() ?? "—"}/{plan.TakeoffVrKnots?.ToString() ?? "—"}/{plan.TakeoffV2Knots?.ToString() ?? "—"}"
                      + $" · Flaps {ValueOrUnknown(plan.TakeoffFlaps)}"
                    : "");
        }
    }
}
