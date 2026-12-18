# MSFS 2024 Virtual First Officer

A free Windows companion for Microsoft Flight Simulator 2024. Choose the mode
that matches how you want to fly.

| Mode | Aircraft | What you do |
| --- | --- | --- |
| [Virtual First Officer](#first-flight) | All six supported aircraft | Fly as Captain and manage the flight computer. The First Officer runs checks, operates supported controls and makes callouts across twelve flows from power-up to shutdown. |
| [Full Flight preview](#full-flight-preview) | iniBuilds A320neo V2 only | Provide a SimBrief plan and supervise automated flight from the stand to a runway stop. Take over for taxi-in and parking. |

**Release scope.** Version 1.0.0 is the stable First Officer baseline. The
preview section describes development on `main`. Check the release notes for
the features included in your download.

## Supported aircraft

- iniBuilds A320neo V2
- iniBuilds A321LR
- iniBuilds A330-300 (GE)
- iniBuilds A310-300
- FlyByWire A32NX for MSFS 2024
- PMDG 737-800

The supported-aircraft set above is stable in v1.0.0. PMDG 777-300ER remains a
**development integration**, not operationally supported, and Asobo 737 MAX 8
remains **experimental**; see their warnings below.

Unsupported aircraft are detected but not controlled. The app does not send
guessed generic commands to an unknown cockpit.

## First Officer features

- Twelve flows covering cold and dark through parking and shutdown
- Aircraft-specific Airbus and Boeing procedures
- Automatic First Officer actions with cockpit-state verification
- Monitoring of Captain actions without requiring app interaction during
  takeoff, approach, landing, or taxi
- Aircraft-specific approach schedules with optional airline-SOP overrides
- Automatic handoff between the most time-critical consecutive flows
- Spoken engine-start, takeoff, configuration, minimums, gear, and landing
  callouts
- `Minimal`, `Standard`, and `Expanded` voice detail
- Optional SimBrief, SayIntentions, and GSX Pro integration
- Optional MSFS 2024 EFB companion for starting and controlling flows without
  leaving the simulator
- Saved flight progress with a clear `New flight / Reset progress` control
- Quiet diagnostic recording for troubleshooting

Routine switch movements are intentionally not narrated. Standard voice mode
focuses on verified configuration changes and operational calls.

## Requirements

- Windows 10 or Windows 11
- Microsoft Flight Simulator 2024
- One of the supported aircraft
- .NET Framework 4.7.2 or newer
- MobiFlight WASM module installed in MSFS for supported Airbus aircraft

The release package contains the required SimConnect client libraries. The
MSFS SDK is not required to run the app.

### PMDG 737-800 and 777-300ER

PMDG SDK data broadcast must be enabled in the aircraft options file:

```ini
[SDK]
EnableDataBroadcast=1
```

For the 777, set this in `777_Options.ini`. The 737 uses its corresponding PMDG
options file. Restart or reload the aircraft after changing the option, then
confirm that the dashboard reports the PMDG SDK connection as ready.

### PMDG 777-300ER development integration

The current `main` branch contains a dedicated PMDG 777-300ER profile with its
own PMDG 777X SDK telemetry, controls, checklists, and twelve-flow gate-to-gate
procedure catalog. The implementation includes automated startup, departure,
cruise, arrival, taxi-in, parking, shutdown, and turnaround handling with
aircraft-specific readbacks.

Version 1.0.0 includes this development integration, which remains subject to
ordered live validation in the simulator. It does not reuse
the PMDG 737 SDK namespace or procedures. Pilots testing a build from `main`
must supervise every action and stop the flow if the reported state differs
from the cockpit. See the
[PMDG 777-300ER integration status](docs/PMDG_777_300ER_SUPPORT_PLAN.md).

### Asobo 737 MAX 8 experimental support

The repository contains a dedicated Asobo 737 MAX profile using native
SimConnect Input Events and aircraft-specific procedures. Flows 1–6 have
received iterative live testing, but the MAX profile is not yet gate-to-gate
validated. The profile remains experimental and development is paused.

Do not rely on its current "Takeoff configuration normal" callout as an
independent trim or flight-control check. Before takeoff, manually verify the
FMC flap/V-speed configuration, stabilizer trim, yoke/elevator movement,
hydraulics, and the aircraft's own takeoff-configuration warning. Flow 7 is
not cleared for unattended use until actual trim, elevator, and control-input
telemetry has been implemented and live validated. See
[Asobo 737 MAX support status](docs/ASOBO_737_MAX_SUPPORT_STATUS.md).

## Installation

1. Download the latest package from
   [GitHub Releases](https://github.com/noscapect/MSFS2024_AI/releases/latest).
2. Extract the complete ZIP file to a normal folder. Do not run the executable
   from inside the ZIP.
3. Confirm that the MobiFlight WASM module is installed when using an Airbus.
4. Start MSFS 2024 and load a supported aircraft.
5. Run `Copilot.exe` from the extracted release folder.

Keep all DLLs beside `Copilot.exe`. Windows may show a SmartScreen warning for
an unsigned community application; verify that the download came from this
repository before allowing it to run.

### In-simulator EFB companion

The v1.0.0 release includes an optional native MSFS 2024 EFB app. It displays
the current flow and step, allows the pilot to start, confirm, pause, resume, or
cancel a flow, and surfaces aircraft telemetry and GSX boarding progress
without Alt-Tabbing.

The EFB remains a thin remote: `Copilot.exe` must be running and continues to
own all procedure, verification, aircraft-control, GSX, and SayIntentions
logic. The EFB cannot send arbitrary cockpit commands.

The release ZIP contains the ready-to-install Community package under
`EFB Community Package\Community`. Close MSFS, copy `noscapect-vfo-efb` into
the simulator's Community folder, and restart MSFS. Developer build and
installation instructions are in
[EFB Companion](docs/EFB_COMPANION.md).

## First flight

1. Load the aircraft at the gate, preferably cold and dark.
2. Start the app and verify that both MSFS and the correct aircraft are shown
   as connected.
3. Select `New flight / Reset progress` when beginning a new sector.
4. Select Flow 1 and press the prominent start button.
5. Perform Captain tasks when requested. Use `Confirm now` only after the
   requested action is complete.
6. Continue through the recommended flows. Enabled flow handoffs will start
   automatically.

The app may restore an interrupted flight after restart. It does not
immediately resume cockpit actions: review the aircraft state and use Resume
only when it is safe. Use `New flight / Reset progress` instead when starting
a different flight.

## Gate-to-gate flows

1. Power Up & Initial Setup
2. Flight Computer & Pre-Flight
3. APU Start & Pushback
4. Engine Start Sequence
5. After Start & Taxi
6. Before Takeoff
7. Takeoff & Climb
8. Cruise
9. Descent Preparation
10. Approach & Landing
11. After Landing & Taxi
12. Parking & Shutdown

The exact actions and ownership differ between aircraft. The loaded aircraft
always determines which procedure profile is used.

## First Officer integrations and callouts

### SimBrief

In First Officer mode, SimBrief is optional. Enter your Pilot ID or username
in the SimBrief settings and import the latest operational flight plan (OFP).

The First Officer compares route, runway, cruise, fuel, flap and takeoff data
against the OFP. You enter FMC or MCDU data yourself and can fly without an
OFP. The Full Flight preview requires an OFP and automates parts of MCDU entry.
Pilots with a paid Navigraph subscription can generate the OFP using the current
AIRAC; the app still connects only to SimBrief and requires no Navigraph login.

### SayIntentions

SayIntentions support is optional and requires its Windows client with an
active flight. The app discovers the active local SayIntentions session; it
does not store the account API credential.

Available features include:

- SayIntentions First Officer voices with automatic local voice fallback
- Read-only ATIS, weather, frequency, gate, and communication information
- Optional, checkpoint-scoped assignment of radio communications to the
  SayIntentions First Officer
- Flow checkpoints that trigger the corresponding native SayIntentions
  Copilot action when its verified SAPI callback is available
- First Officer transmissions and ATC responses mirrored into the activity log
- IFR, pushback/start, taxi, and takeoff steps remain open until the matching
  SayIntentions ATC clearance is detected

SayIntentions owns each delegated ATC conversation, including the audible
First Officer request, ATC response, readback, and automatic radio tuning. This
app triggers the native Copilot workflow at the matching flow checkpoint and
monitors communication history before advancing. It never selects or tunes a
frequency. If SayIntentions is unavailable, built-in MSFS ATC remains the
normal fallback.

### Voice callouts

- **Minimal:** essential takeoff, gear, minimums, and landing calls
- **Standard:** adds verified flap, speedbrake, stable-approach, and takeoff
  configuration calls; recommended for normal use
- **Expanded:** also adds selected autobrake/APU status and checklist
  completion calls

SayIntentions may apply the language configured for its First Officer. The app
always supplies standard operational callouts in English.

### GSX Pro

GSX Pro support is optional beta functionality. When enabled under **Manage
integrations**, the app can request the user-configured boarding service and
coordinate **Prepare for Pushback and Departure** with the normal preflight and
engine-start flows. GSX remains responsible for service configuration,
aircraft and airport profiles, doors, loading, deicing, and pushback choices.

In First Officer mode, you answer contextual GSX prompts. The
integration does not take control from another GSX-aware add-on without an
explicit recovery choice, and normal flows remain available when GSX is not
installed or disabled.

## First Officer limitations

- You fly the aircraft, manage the FMC or MCDU and verify the altimeter
  setting, including QNH/STD transitions. Use the aircraft checklists.
- Airline procedures vary. The included configuration is a practical standard
  profile and can be overridden where settings are available.
- Aircraft or simulator updates can change cockpit interfaces. Stop the flow
  and take over if the displayed state does not match the cockpit.
## Full Flight preview

**Development build on `main` · iniBuilds A320neo V2 only.** Stay ready to
take over. A complete cold-and-dark flight through landing still needs live
simulator validation. Select **Return control** to resume the regular First
Officer workflow at the current step.

### Before you start

1. Generate a current **A20N** SimBrief plan with both runways and an ILS arrival.
2. Enter your Pilot ID or username in **Integrations** and configure the
   corresponding SimBrief Pilot ID in the iniBuilds tablet.
3. Load cold and dark at the departure stand with the parking brake set,
   engines off and external power available. Enable the MSFS Coherent
   debugger in Developer Mode for tablet automation.
4. Use built-in MSFS ATC for the departure taxi and ILS sequences described
   below. Choose any startup options before selecting **Start Full Flight preview**.

### Startup options

For a faster cold and dark start, select **Quick Depart** next to
**Start Full Flight preview** before starting the flight. This skips GSX passenger
boarding and baggage loading. The tablet still applies the planned SimBrief
weights and fuel instantly. GSX pushback remains available. The switch defaults
to off, remembers your choice and leaves normal First Officer flights unchanged.
If an external GSX boarding service has already started, it must finish first.

Enabling **Quick Depart** reveals **Fast Setup** beside it. This optional
setting skips the three simulated fire tests and starts the APU after ADIRS
selection. Cockpit setup and MCDU preparation continue during startup.
Flow 3 still waits for APU availability and bleed before disconnecting external
power. Turning Quick Depart off hides Fast Setup and restores normal checks.
Allow time for MCDU programming, ATC clearance and tug arrival.

### Parked setup and boarding

The preview fetches the latest plan and manages electrical power, ADIRS NAV,
lights, signs, fuel pumps, APU start and bleed. It runs the fire tests unless
Fast Setup is active. It checks off Flow 1
after verification and continues with the standard First Officer flows.

Full Flight sets both flight directors and local QNH from simulator weather
and checks their readbacks before continuing. It selects FMGC, opens INIT A,
and requests the current SimBrief plan using the pilot ID configured in the
iniBuilds tablet. It checks the native tablet airport fields and the aircraft's
OFP and route receipts. With the MSFS Coherent debugger available in Developer
Mode, Full Flight imports SimBrief on the tablet's Payload page and selects
Instant loading after verifying the planned passenger count and weights. It confirms
actual payload and fuel through simulator telemetry. With Quick Depart off and
GSX auto boarding enabled, it sends the passenger count to GSX. If boarding is already underway, it gives
GSX time to finish before applying the load.
It uses the departure runway, takeoff weight and live simulator
weather to calculate and confirm takeoff data through the native tablet and MCDU.
The stock simulator route API loads and reads back the departure and arrival
procedures. Full Flight enters the INIT B weights using the tablet loadsheet
and checks the resulting FMGS takeoff weight. SayIntentions can request
clearances when Copilot communications is enabled. With built-in ATC, Full
Flight files the route and uses the simulator's Communications choices to
request and verify IFR and pushback clearance.
With automatic GSX boarding enabled and Quick Depart off,
the app starts boarding after verifying the tablet load, uses GSX's recommended handler when
listed, boards both pilots and cabin crew, and waits for GSX to finish boarding
and loading baggage. The reported boarded count must match SimBrief.
It declines early tug attachment during preflight.

### Pushback and departure taxi

After confirming APU power, departure configuration, closed doors and
clearance, Full Flight continues automatically into pushback. It uses the GSX
pushback route when available and the MSFS tug as its fallback.
The MSFS tug performs a short straight push. Copilot starts Engine 2 and then
Engine 1 when the tug sequence permits it, and records the regular Flow 4 checks.
Once the tug is clear and the parking brake is set, Flow 5 uses the named
taxiways from built-in MSFS ATC to plan a route to the runway holding point.
It targets 20 knots on clear straights and up to 10 knots in corners. Flow 5
requires a verified stop short of the runway with the parking brake set.

### Takeoff and cruise

Flows 6–8 continue from that stop without a separate start button. Copilot
checks the runway entry and FMGS takeoff speeds, requests takeoff clearance
from built-in MSFS Tower, lines up and rotates at the FMGS VR. It engages the
A320 autopilot for the managed departure, sets the FCU from ATC climb
clearances and records the regular flows as they complete. The brake stays set
while waiting at the holding point for tower clearance. If conditions change
during lineup, Copilot adjusts engine anti-ice. Before takeoff it holds the
brakes and waits for both switches to match, then resumes automatically.

After level-off, Full Flight keeps monitoring cruise. It can stabilize the
aircraft after an AP1 disconnect and attempt to re-engage it within the
monitored flight envelope. It also checks cruise altitude hold and engine
anti-ice against simulator conditions. The preview also monitors managed speed and autothrust.

### Descent, ILS and rollout

Full Flight uses the planned arrival and ATC restrictions to manage descent.
It submits PERF APPR data during descent. **Verify the values on the MCDU.**
If ATC leaves the aircraft high or vectors it away from final, the preview can
use the SimBrief descent plan and planned ILS geometry to guide the intercept.

For autoland, the preview checks localizer and glideslope capture, both
autopilots, landing configuration and Tower clearance for the same runway.
If final checks fail, it can initiate a go-around and return control to you.
After touchdown, Full Flight slows for a mapped runway exit and verifies the
aircraft is clear before requesting the assigned stand and taxi route.
Flows 11 and 12 cover after-landing checks, taxi-in, gate parking, engine
shutdown and GSX deboarding when available. The APU and batteries stay on
for the next flight. Load a fresh flight plan before departing again.
If the scenery or ATC clearance cannot provide a connected route, Copilot
stops and reports why. This arrival sequence still needs end-to-end simulator testing.

### Cockpit camera

MSFS treats the left-seat pilot as the player's avatar in this aircraft. The
simulator hides that avatar in cockpit-camera views. Full Flight preserves the
current camera and uses the aircraft's existing animated copilot.

## Troubleshooting and issue reports

If an automatic action fails:

1. Pause or cancel the active flow and keep control of the aircraft.
2. Note the aircraft, flow, step, and approximate time.
3. Use **Export diagnostics** or **Copy last diagnostic** in the app.
4. Open a report in
   [GitHub Issues](https://github.com/noscapect/MSFS2024_AI/issues) and attach
   the exported information.

Normal diagnostic and flight-recording retention is limited automatically so
the app does not continuously consume disk space.

User data is stored under:

```text
%LOCALAPPDATA%\MSFS2024_AI
```

Deleting this folder resets settings, saved progress, logs, diagnostics, and
retained flight recordings.

## Documentation

- [Detailed gate-to-gate checklist](docs/checklist.md)
- [Supported-aircraft and live-test status](docs/LIVE_TESTS.md)
- [Asobo 737 MAX development status](docs/ASOBO_737_MAX_SUPPORT_STATUS.md)
- [iniBuilds A310-300 support status](docs/A310_SUPPORT_PLAN.md)
- [PMDG 777-300ER integration status](docs/PMDG_777_300ER_SUPPORT_PLAN.md)
- [SayIntentions integration status](docs/SAYINTENTIONS_INTEGRATION_PLAN.md)
- [SimBrief integration](docs/SIMBRIEF_INTEGRATION_PLAN.md)
- [Product roadmap](docs/ROADMAP.md)
- [Architecture and contributor information](docs/ARCHITECTURE.md)

## Disclaimer

This is an independent freeware community project. It is not affiliated with
or endorsed by Microsoft, Asobo Studio, iniBuilds, FlyByWire Simulations,
PMDG, Boeing, Airbus, MobiFlight, SimBrief, or SayIntentions.AI. Use it only
for flight simulation.
