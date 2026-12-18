# Architecture

## Application layers

### External application

Provides the management interface, settings, logs, procedure controls, flight
overview, and pilot interaction.

### MSFS 2024 EFB companion

Provides an in-simulator presentation and control surface so a single-screen
pilot does not need to Alt-Tab. It is an official EFB app built with the MSFS
2024 EFB SDK and communicates with the external application through CommBus.

The EFB is not another procedure engine. It renders desktop-owned snapshots
and can request only an allow-listed set of procedure operations. The C#
application validates protocol version, current procedure state, current
aircraft flow catalog, and SayIntentions handoff state before placing any
operation on the existing command queue.

```text
MSFS EFB TypeScript app
        ⇅ versioned JSON / CommBus
CopilotService command and snapshot bridge
        ⇅
Existing procedure, aircraft, GSX, and SayIntentions subsystems
```

### Runtime and session ownership

`CopilotService` orchestrates application runtime, UI, and integration
coordination. Dedicated components own connection, session, and runtime
bookkeeping where that state has been extracted:

- `SimConnectSessionManager` owns SimConnect connection and session lifecycle.
- `SimConnectRegistrationService` and `SimConnectContracts` own SimConnect
  registration contracts and registration ownership.
- `CockpitAutomationScheduler` owns queued cockpit automation scheduling;
  `AutomationRuntimeGeneration`, `GenerationBoundCockpitAction`, and
  `AutomationInvalidationPolicy` bind queued work to the active
  aircraft/session generation and invalidate stale work safely.
- `PendingAircraftVerificationState` owns pending command/readback verification
  state.
- `MobiFlightAdapterSession` owns adapter readiness, runtime session state, and
  the ordered v27 runtime registration catalog.
- `EfbCompanionTransport` owns CommBus chunk, session, and throttle transport
  state.
- `SayIntentionsRuntimeState` owns passive SayIntentions runtime/session state.

`CopilotService` remains the main orchestration/UI class; not every
responsibility has been extracted from it.

### Procedure engine

Owns the gate-to-gate state machine. Each procedure contains ordered and
conditional steps with:

- Preconditions
- Assigned crew role
- Action
- Verification
- Timeout and retry policy
- Failure handling
- Spoken or displayed callout

### Aircraft domain

Represents normalized aircraft state such as electrical power, engines, lights,
flight controls, autoflight modes, navigation, radios, doors, and ground
services. Procedures depend on this normalized model rather than raw SimVars
or aircraft-specific SDK structures.

### Aircraft adapters

Maps normalized state and commands to:

- SimVars
- SimConnect Key Events
- SimConnect Input Events
- MobiFlight calculator execution for native command-LVar pulses
- MobiFlight native-variable monitoring
- PMDG NG3 SDK client-data monitoring and control events

Every capability is marked as supported, unsupported, read-only, or requiring
manual confirmation.

The application is structured around aircraft-family adapters rather than a
single A320-specific flow. Stable v1 supported profiles are:

- iniBuilds A320neo V2
- iniBuilds A321LR
- iniBuilds A330-300 (GE)
- iniBuilds A310-300 (dedicated gate-to-gate native adapter)
- FlyByWire A32NX for MSFS 2024
- PMDG 737-800

Development and experimental profiles present in the codebase are PMDG
777-300ER (development integration) and Asobo 737 MAX 8 (experimental).

iniBuilds command/state pairs and the mandatory momentary-command workflow are
defined in `docs/NATIVE_CONTROL_STRATEGY.md`. Each supported aircraft has its
own procedure and checklist library. The iniBuilds A320neo V2 owns a dedicated
fuel-pump control profile that locks its six live-verified commands and native
readbacks away from the A321, A330 and FBW implementations. The live-validated A321LR also owns an
aircraft-specific control profile for its flap and sign-selector mappings;
generic flap-surface fallbacks are forbidden for this aircraft. A330 changes
must use A330-specific code paths and may not weaken A321 completion
conditions or command mappings. FBW-specific mappings use their own adapter
and procedure libraries through the same normalized state/action model.

The A330 additionally owns an `a330` procedure-command namespace. Runtime
dispatch rejects those commands for every other aircraft variant. Automated
contracts verify dedicated procedure/step instances and freeze the validated
A330 flow, role, command, and checklist structure.
Its SimBrief input is optional and aircraft neutral; A333 matching and the
no-active-OFP path are covered independently.

### Stable-aircraft regression boundary

The iniBuilds A321LR is a frozen, end-to-end validated profile. Changes for
another aircraft must not alter `A321ProcedureLibrary`,
`A321ChecklistLibrary`, or `A321ControlProfile`. Automated tests assert that
aircraft detection selects all twelve dedicated A321 definitions, that the
physical flap handle remains the only flap-detent authority, that live-tested
flap commands remain unchanged, and that sign selectors are verified by their
actual AUTO/OFF positions. Intentional A321 bug fixes or features may update
this baseline only with matching tests and renewed live validation.

Dormant FlyByWire A380X research code may exist in the repository for future
development, but the aircraft is not exposed as a supported public profile.

PMDG 737-800 support is implemented as a separate Boeing aircraft family.
Airbus aircraft use separate A320, A321, A330, A310, and FBW procedure libraries;
Boeing procedures live in `B737ProcedureLibrary`. `ProcedureCatalog` selects
the correct catalog from the loaded aircraft so the user still sees one app.
PMDG cockpit state is read from
the official `PMDG_NG3_Data` client-data area and controls are sent through
`PMDG_NG3_Control` or aircraft-confirmed PMDG `ROTOR_BRAKE` switch events
where required.

The A310 is a legacy-Airbus boundary, not part of `IsSupportedA320` or the
modern iniBuilds Airbus command family. `A310ProcedureLibrary`,
`A310ChecklistLibrary`, and `A310ControlProfile` own its complete current
twelve-flow implementation, checklists, commands, and native state. Automatic
actions stay inside the A310 namespace and require an independent native
readback; intentionally manual actions preserve this boundary where no safe
interface exists. See `docs/A310_SUPPORT_PLAN.md`.

The Asobo 737 MAX is a second, independent Boeing profile. It uses
`Asobo737MaxProcedureLibrary`, `Asobo737MaxChecklistLibrary`, and
`Asobo737MaxControlProfile`; it must never inherit PMDG SDK structures,
ROTOR_BRAKE codes, or PMDG completion assumptions. Native Input Event values
are aircraft-specific and may be inverted relative to visually similar
switches. MAX telemetry must remain authoritative when generic iniBuilds or
Airbus runtime variables are also present.

The MAX profile is not yet inside the stable-aircraft regression boundary.
In particular, no verified telemetry currently exists for FMC takeoff-flap
selection, stabilizer trim, elevator position, pilot yoke input, Speed Trim
System commands, MCAS commands, or the aircraft takeoff-configuration warning.
Procedure completion must not imply those unobserved states are normal.

The PMDG 737-800 is a frozen, gate-to-gate live-validated profile. Its twelve
procedures and checklists are separate objects, every automatic command is
required to remain in the dedicated `pmdg` command namespace, and no PMDG
command may be shared with a released Airbus profile. A cryptographic
gate-to-gate structure fingerprint detects unreviewed step, role, command, or
checklist changes. Variant-routing tests also prevent another 737 or Airbus
title from silently inheriting the PMDG implementation. Intentional PMDG
changes require updated tests and renewed proportional live validation.

These contracts prevent unrelated aircraft work from silently changing the
released PMDG flow. Shared transport and normalized-domain changes still run
the complete regression suite before release; no software test can guarantee
compatibility with future simulator or aircraft updates.

PMDG 777-300ER integration is a separate, pre-operational boundary. Exact
aircraft detection and the official `PMDG_777X_Data` / `PMDG_777X_Control`
identifiers live in `Pmdg777ControlProfile`. A detected 777 does not route to
the 737 procedure library, parse `PMDG_NG3_Data`, or send NG3 controls. Its
dedicated 777X telemetry parser, commands, readbacks, twelve-flow catalog, and
matching checklist set are implemented, but it remains excluded from
`IsSupportedAircraft` until ordered live validation is complete. Flows 1 and 2
use a read-only subset of the exact
777X data structure. A data block is accepted only when its aircraft-model byte
identifies the 777-300ER; the zero-filled client area that exists when PMDG data
broadcast is disabled is never treated as ready. Flow 1 uses the PMDG battery,
external-power, bus-tie, hydraulic, wiper, gear, alternate-flap and ADIRU
fields, with deliberate 3–5 second per-item scan intervals. The generic MSFS
battery state is explicitly not a 777 switch-position readback.

Flow 2 follows the app's established Boeing division: explicit Captain flight
deck, UFT, CDU and clearance work precedes the detailed First Officer preflight.
The FO scan is split into PMDG-checklist system groups instead of one broad
proxy gate. Executable gates use exact PMDG fields for the emergency-light
selector and its separate guard, navigation light, right flight director,
display sources and formats, console positions, IRS alignment, CDU
route/performance/takeoff values, and `ECL_ChecklistComplete[0]`. MCP setup is
kept in Before Start, where the PMDG checklist places it. A failed automatic
action retries the same step; Resume never advances past it.

The automation-first contract forbids manual-confirmation placeholders for
virtual-FO work. Flow 2 therefore has no manual FO steps: deterministic panel
configuration is executed through PMDG controls, checks advance from PMDG
readbacks, and the final virtual-FO PREFLIGHT verification is derived from the
complete readback set. Manual steps in this flow are reserved for genuine
Captain setup and clearance work.

### Full Flight Mode

Full Flight is the proof of concept for Gatebound's autonomous passenger
experience. One start action begins a continuous gate-to-gate run. Procedure
boundaries record normal flow progress and advance automatically when their
conditions are verified. The player can choose **Return control** during a run.
The proof of concept is limited to the iniBuilds A320neo V2. Support for other
aircraft may follow once the full run works reliably on this aircraft.

The desktop preview owns a short-lived SimBrief plan and includes
pushback, engine start and departure taxi on the iniBuilds A320neo V2. It reuses First Officer
commands and readback predicates, verifies each fuel pump individually, and
waits for the verified APU master to settle before sending START. It acquires
control when the First Officer runner has no active procedure and releases it
on completion, user cancellation, loss of a required readback, or a simulator
session change.

Parked setup records Flow 1 in the regular completion list after the engine
and APU fire tests and the normal checklist pass. Full Flight then uses the
standard preflight and APU/pushback flows. It requests clearance through
SayIntentions when enabled and reuses the GSX boarding coordinator. After
verified clearance and departure preparation, the same Full Flight run
requests a GSX route or the native tug, waits for actual movement, and runs the
ordinary Flow 4 engine-start sequence using native A320 controls and existing
starter, fuel flow, and stabilization readbacks. It starts Flow 5 after
verifying the tug is clear and the parking brake is set. MCDU tasks keep
their normal checkpoints.

The desktop stores Quick Depart in FullFlightQuickDepart, defaulting to off.
The choice is locked during a run. It suppresses both automatic boarding
request paths and the GSX boarded-count check without recording a fictitious
boarding completion. The native tablet still applies and verifies SimBrief
weights and fuel. Active GSX boarding states 4 and 5 still block pushback.

For pushback, a recent SayIntentions heading takes priority. Otherwise
PushbackLane uses true heading and the airport taxi graph to estimate the
direction toward a reachable departure hold. GSX menu selection falls back
to the existing route policy when no match is available. The taxi planner
first follows the ATC names in order, then tries short mapped connectors
from a paved start. Departure hold selection considers runway separation and
remaining length along the runway axis. Runway entry is checked separately.

Before the takeoff roll, Full Flight retries mismatched engine anti-ice
switches at four-second intervals. During stabilization it holds the brakes
and commands idle until both readbacks match, then restarts the thrust ramp.
After 30 seconds without confirmation it stops and reports both readbacks.

The public SimConnect AI flight-plan API targets AI-controlled aircraft.
BeyondATC documents control of the aircraft it injects. The Full Flight
controller uses the loaded aircraft's simulator controls and will use its
built-in flight management and autoflight.
[SimConnect AI flight-plan API](https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/ai-object/simconnect_aisetaircraftflightplan/)
[BeyondATC traffic documentation](https://wiki.beyondatc.net/knowledge-base/live-traffic/)

The A320neo V2 dispatch import uses the existing MCDU FMGC, INIT and INIT
REQUEST keys. The live MCDU page and subsystem readbacks guard the line-select
keys. The matching iniBuilds OFP cache, generated route file and tablet airport
fields verify the upload. The cache includes the planned payload and block fuel.
Full Flight uses the local MSFS SDK Coherent debugger to invoke the native
Payload page's SimBrief and Instant loading controls. If INIT REQUEST reports
an error or the tablet still has a missing or stale route after 12 seconds,
Full Flight opens the parked tablet's OFP page and requests the current
release. Failed requests retry with increasing delays up to one minute.
Only OFP refresh can replace a mismatched airport pair. The fallback verifies
both airports, flight number, aircraft type and release time before allowing
payload loading. The adapter requires an
exact A320neo tablet, a parked aircraft with engines off and a matching airport
pair. It checks the tablet's planned payload and fuel against the current OFP
before applying the load. Aircraft payload and fuel telemetry independently
verify completion. The session cancels pending tablet commands when control is
returned. After load verification the native Take Off page selects the OFP
runway, uses the planned takeoff weight and live simulator weather, and sends
the calculated speeds to the FMGS. Full Flight verifies the active runway
against the tablet takeoff distance and confirms the uplink on the PERF page.
The simulator's route interface supplies the active FMGS procedure and route
readback. INIT B uses the tablet loadsheet and the FMGS takeoff-weight
readback. Built-in ATC filing is verified against the ATC route, and radio
clearances use current Communications options and the aircraft's replies.
[iniBuilds SimBrief import](https://forum.inibuilds.com/topic/24119-how-to-import-flightplans-from-simbrief/)
[iniBuilds WASM paths](https://forum.inibuilds.com/topic/24256-how-to-clear-the-wasm-folder/)
[MSFS Coherent debugger](https://docs.flightsimulator.com/msfs2024/html/6_Programming_APIs/JavaScript/Coherent_GT_Debugger.htm)

For an ILS arrival the controller reads runway elevation, final approach fix
altitude, frequency and front course from simulator facilities. It rounds
frequency to the channel and checks NAV1 through NAV4. Frequency and signal
must match on the same receiver, allowing independent VOR autotuning.
Full Flight compares ATC targets with SimBrief descent fixes and a distance
profile based on groundspeed and destination elevation. On downwind it
estimates remaining distance via the final intercept. The FCU altitude is
a managed descent limit. The aircraft FMGS flies the loaded constraints.
Level segments do not trigger open descent. Full Flight reserves open
descent for a selected-heading ILS intercept. This does not independently
validate the loaded procedure against charts or local minima. If the imported
navlog lacks descent coordinates, it can read the aircraft XML for the same
A20N release, origin and destination. Lower ATC targets remain useful during
descent. Explicit approach altitude restrictions override the profile.
On inbound final, runway coordinates and true course let Copilot reject
diverging headings and aim for the localizer before the estimated three-degree
glideslope intercept. The published fix altitude takes priority over late
unrestricted altitude changes once selected. Without a fix altitude, the
profile cannot select that final intercept. It uses the
normal A320 landing checklist for lights, flaps, gear, spoilers and
autobrake. Autoland requires localizer and glideslope capture, both
autopilots, landing configuration and Tower clearance. Full Flight verifies
touchdown for Flow 10. The arrival ground controller uses SimConnect taxi
paths and holding markings to choose an exit ahead during rollout. It
confirms clearance from the runway before requesting a taxi route from
the active ATC provider. A route must lead to the assigned scenery stand
without crossing a runway. Flow 11 handles after-landing checks while
Flow 12 verifies the brake, APU power and engine shutdown at the stand.
Full Flight keeps the aircraft powered for a turnaround and waits for
GSX to report deboarding complete when that service is available. The
preview still needs end-to-end simulator verification.
[MSFS runway facility data](https://microsoft.github.io/msfs-avionics-mirror/2024/docs/api/@microsoft/msfs-sdk/interfaces/AirportRunway/)

Departure taxi matches the active ATC clearance to SimConnect taxi nodes,
paths and runway holding points. The A320 controller uses live position, heading,
groundspeed and calibrated throttle inputs to follow the route. It targets
20 knots on clear straights, up to 10 knots in corners, and lower speeds on
narrow sections and near the holding point. Full Flight completes Flow 5
after it verifies the aircraft is stopped short with the parking brake set.
For an intersection departure that needs shorter-runway performance, Full
Flight plans the lineup from scenery data, recalculates takeoff speeds on the
iniBuilds tablet, and verifies the FMGS entries before requesting takeoff
clearance. It checks the actual runway remaining again after lineup.
[SimConnect facility definitions](https://docs.flightsimulator.com/msfs2024/flighting/programming-apis/simconnect/api-reference/facilities/simconnect_addtofacilitydefinition/)

### SimConnect transport

Maintains the simulator connection, subscriptions, event transmission,
reconnection, and raw telemetry. It contains no procedural decisions. A
simulator disconnect invalidates all MobiFlight runtime registrations and
cached native values; the ordered SimVar table is rebuilt before native
readback is accepted after reconnecting.

### Flight telemetry and replay

The app records one normalized aircraft-state snapshot per second while a
flight is active. Recordings are finalized after landing and one minute
stationary, and retention is limited to the newest three flights. Replay feeds
the same normalized state into the procedure engine at 10x speed while
simulator commands are suppressed.

### Voice queue

Spoken callouts normally use one non-overlapping priority queue. Time-critical
takeoff and initial-climb calls use a lightweight high-rate SimConnect feed and
the local speech engine even when SayIntentions voices are enabled, avoiding
network and intercom latency. Configuration speech such as gear, ground
spoilers, and flap retraction is dispatched with the command while mechanical
verification continues independently. Minimums and landing calls are ordered
ahead of routine queued speech;
when SayIntentions voices are enabled, the queue also observes all three
`SIAI_INTERCOM*_RECEIVING` signals. A callout is submitted only after the
intercom has remained quiet, and the next callout waits for SayIntentions
playback to finish. Engine-start milestones retain their order and expire if a
long cabin routine would make them operationally stale. Calls with equal
priority preserve their original sequence.

## Operational state

```text
ColdAndDark
  -> CockpitPreparation
  -> ReadyForBoarding
  -> BeforeStart
  -> EngineStart
  -> AfterStart
  -> TaxiOut
  -> BeforeTakeoff
  -> Takeoff
  -> Climb
  -> Cruise
  -> DescentPreparation
  -> Descent
  -> Approach
  -> Landing
  -> AfterLanding
  -> TaxiIn
  -> Shutdown
  -> Secured
```

Transitions use aircraft state and explicit pilot authorization. They are not
based only on elapsed time.

Active and completed flow progress is persisted across restarts. The
`New flight / Reset progress` action clears only that procedure-session state;
user settings and the retained telemetry recordings are preserved.

## Safety model

The application separates deciding from doing:

1. The procedure engine requests a normalized action.
2. The aircraft adapter checks whether it supports that action.
3. Preconditions are evaluated against a recent state snapshot.
4. The adapter transmits the mapped simulator command.
5. Telemetry verifies the expected postcondition.
6. Failure is reported and the procedure pauses, retries, or requests manual
   completion according to policy.

No future AI component receives direct simulator-control access.

