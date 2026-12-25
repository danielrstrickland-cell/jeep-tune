# Jeep Tune

A small Android app that copies the flash memory out of a 1998 Jeep JTEC engine
computer through a GearWrench/XTOOL Bluetooth OBD dongle (Chrysler SCI). It saves progress every 64 bytes and
can resume, then compares two full reads to give a verified copy.

**Read-only.** The app can only send line set-up, engine-speed and battery reads, and the flash-read request
(`26 HH MM LL`). An allow-list in code (`core/.../Frames.java`) throws on anything else, and tests check that
it refuses erase, reset, write-memory and actuator frames.

## While a read runs

- **Background read.** A foreground service (type `connectedDevice`) shows an ongoing notification
  ("Reading flash 42% — 110 / 256 KB · 12.6 V") with a **Stop** action (pause & save, resumable). Leaving the app,
  locking the screen or rotating does not stop the read. The service holds a partial wake lock, and the screen
  stays on while the app is open, only while a read runs. On Android 13+ the app asks for the notification permission.
- **Battery guard.** Battery is checked at least every 5 s and every 256 bytes (existing allowed frames only). Below 12.0 V
  the read pauses (progress saved, no flash requests sent, battery and engine speed still checked every 2 s) and carries on
  above 12.4 V. The screen and notification say "Paused — low battery". Engine speed above 0 still ends the read.
  Logic: `core/.../BatteryGuard.java`.
- **Export.** After "Read again & compare" gives a verified copy, **Export verified copy** opens the share sheet with
  the `.bin` and a `.sha256` text file (`sha256sum -c` line, part number placeholder, job id). Nothing is uploaded by the app.

## Dongle-busy signal for Jeep Dash

Jeep Tune owns the dongle while reading. It tells Jeep Dash (`com.strickland.jeepdash`) with an explicit broadcast:

- Action: `com.strickland.jeeptune.action.DONGLE_BUSY`, sent with `setPackage("com.strickland.jeepdash")`.
- Extra: boolean `busy`.
- `busy=true` when a read starts, then repeated every 30 s as a heartbeat while reading.
- `busy=false` when the read completes, fails or is stopped, and always from the service's `onDestroy`.
- Receiver side: register for the action (manifest receiver, exported) and treat the dongle as busy until `busy=false`
  or until about 90 s pass with no heartbeat (covers a killed Jeep Tune process).

## Links to Jeep Dash

- **Live in the editor.** When Jeep Dash is linked and reading, the table editor (Edit, Grid, tables with rpm and MAP axes) outlines the cell the engine is in (teal) and fills each cell you have driven through with a figure: fuel trim (short plus long, with a green, amber or red bar), timing, or the highest knock sensor volts, switched with Trim, Timing and Knock above the grid. Only values the dash actually read and sent are counted; a cell with no reading for a value shows nothing. The readings are kept (about an hour) and fill any table you open; Clear live empties them. The dash sends what it already reads, so open its Jeep Center Live tab or a Tune log with trims, timing and knock to feed them. Nothing is sent to the Jeep.
- **Drive logs.** Simulate has From Jeep Dash: it lists the drive and tune logs in Jeep Dash (newest first) and replays the one you pick, no file hunting. Only this app can read them from Jeep Dash.
- **Open from the dash.** Jeep Dash's Home has a Jeep Tune tile.

## Help: getting around (one workspace)

Every screen has the same bar across the top with the four steps of the job. Tap a step to go there; each screen keeps its place.

1. **Read** copies the engine computer to a file. The line under it shows the last verified read.
2. **Tables** is the workspace: the list of tables on the left (under Spark, Fuel, Idle and shift), the table in the middle, tools on the
   right. The **View / Edit** switch above the table changes between looking (compare, hit map, replay, slice) and changing values.
   Both show the same table, and Edit takes the file that is open in View. **Grid / 3D / Slice** sits next to it.
3. **Simulate** replays a drive log against the edit and shows the estimated dyno.
4. **Export** saves the edited `.bin` (it asks first, and says so when there is nothing to export). Nothing is ever sent to the Jeep.

The line under "Jeep Tune" is the file the screen is working on. A table marked **unsure** is not confirmed in the definition yet;
**edited** marks tables you have changed.

**Theme** (top right) picks the look: Midnight, Galaxy, Forest or Daytime. It also sets the table colours. The screens are flat glass
panels with no blur or animation, so they cost the tablet nothing once drawn.

## Tables (calibration viewer)

The **Tables** step, with the switch on **View**, is a **read-only** viewer for calibration tables in a `.bin` you already have
(a saved read, or any file via the file picker). It never talks to the engine computer, sends no dongle frames (the `Frames.java`
allow-list is untouched), and never writes or edits a `.bin` (editing is the **Edit** side of the switch, below).

- Shows the file name, a part-number check against the definition (the part number is stored as BCD digits at flash 0x273F, also 0x2746; the viewer shows "Part 56041519 ✓" or what the file holds instead), and the SHA-256 (tap to copy).
- Table list: Spark A (EGR off), Spark B (EGR on, not used), After-start spark, Fuel A (EGR off), Fuel B (EGR on, not used), Charge temp retard, Coolant retard, Idle spark curves, Idle rpm, 3-4 shift.
  **Scalars** on the right lists rev limit, speed constant and others with units; **Changes** appears next to it when a compare file is open. **Open**, **Compare** and **Tune log** are in the file card above them. A `?` means the definition is not confirmed yet.
- Views: **Grid** heat map (rpm rows, MAP columns, tap a cell for address, raw and scaled value; pinch to zoom, swipe to change table),
  **3D** surface, **Blocks** and **Slice** (slider picks an rpm row, value vs MAP). Curves show as a line chart.
  **3D** is the smooth Studio look: a subdivided surface in a navy to coral ramp, a floor grid, and rounded values on the walls. **Blocks** shows the same view as one block per cell with its value on top. The choice is remembered and shared by View and Edit.
  Tables whose axes are not known yet show index numbers 0..n.
- **Compare with...** (default pick: the first verified read): differing cells are outlined (warm = raised, cool = lowered),
  **Changes** lists cells and bytes, including bytes outside any known table. **Ghost stock** draws the compare file under the 3D surface.
- **Tune log...** loads a Jeep Dash tune-log CSV (header lines start with `#`; columns named rpm and MAP, any case). **Hit map** colors
  cells by samples spent there. The replay bar plays, pauses and scrubs the log (1x / 4x / 16x) with a dot and a fading trail on the grid and 3D.
- **Live dot:** while the viewer is open it listens for the broadcast `com.strickland.jeepdash.action.LIVE` from Jeep Dash
  (float `rpm`, float `map_kpa`, long `t`) and shows a dot at the current cell.

## Edit tables (calibration editor)

**Edit** on the Tables step (it takes the file open in View) changes calibration values on a
**working copy** of a `.bin` and exports a new file. **It never sends anything to the engine computer**: it does not use the dongle, and the
`Frames.java` allow-list is untouched. The file you open is never changed.

- **What can be edited:** every table, curve and scalar in the definition: Spark A/B, After-start spark, Fuel A/B, the retard tables,
  idle spark curves, idle rpm, 3-4 shift, and the scalars (rev limit, rev limit hysteresis, speed constant, and others). Axis breakpoints
  are not editable. A `?` means the definition is not confirmed yet; editing those raises a caution.
- **Decel fuel cut (scalars):** the computer stops the injectors on a closed-throttle coast once rpm is above idle target plus the
  *starts* value (stock 1696, so about 2400 rpm) and brings fuel back under idle target plus the *ends* value (stock 502, about
  1200 rpm). Each has a 0 C end and an 80 C end (a two-point curve; stock has both ends the same, keep them the same). The delay
  and pulse-width values are listed but their units are not confirmed. Found by disassembly, not yet checked against a coast log.
- **Opening:** only a file that has the 56041519 part number and passes the computer's own checksum is accepted. The edit in progress is
  saved after every change and picked up again next time (undo history is not kept across restarts).
- **Selecting:** tap a cell, drag for a block, tap a row or column heading for all of it, tap the top-left corner for the whole table.
- **Side panel:** shows the selection and how far it is from stock, four step buttons (degrees in 0.5 / 1.0, fuel in 1% / 5%, other
  tables in stored steps), **Set**, **± %**, **Smooth** (averages each selected cell with its neighbours) and **Stock**
  (puts the selection back). Changed cells are outlined warm (raised) or cool (lowered); the list marks changed tables **edited**. **Undo**, **Redo** and **Show stock** are at the bottom of the panel.
- **3D** switches the grid to the same 3D surface as the Tables viewer (drag to orbit, pinch to zoom, double-tap to reset), showing your
  edited table with stock as a translucent ghost and changed cells tinted. Tap a cell on the surface to select it; the side panel then
  edits it and the surface updates. Block selection is done in the grid. Curves show as a line chart.
- **Undo / Redo** step through edits (up to 200). **Show stock** flips the grid to the stock values and back.
- **Changes** lists what differs from the opened file per table; tap to jump there, **Revert** to put that table or scalar back.
- **Flags** (red = danger, amber = caution):
  - *Knock-prone:* any spark raised (danger at 60 kPa MAP and above, caution below), or a retard table pulling less timing.
    The 5.9 has no knock sensor, so nothing pulls timing back by itself.
  - *No effect:* Spark B and Fuel B are the EGR-on tables. The stock calibration has EGR switched off (enable thresholds at
    0x39B8-0x39BF), so the computer always runs Spark A and Fuel A. Edits to the B tables get a "no effect" caution instead of
    knock or lean flags.
  - *Lean:* fuel lowered (danger at 60 kPa and above, where wide throttle runs open loop; caution below). Fuel raised is a note.
  - *Exhaust heat:* Spark A/B pulled in the closed-throttle coast cells (25 kPa and under, 1400 rpm and up; danger when a cell
    is left under 10 deg), or the decel fuel cut start raised. Both put fire in the exhaust: pops, hotter valves and manifolds,
    and flame at any exhaust leak. A lowered decel fuel cut end is flagged as a stall risk.
  - Rev limit raised, idle target lowered (stall risk), speed constant changed, and any edit to an unconfirmed (`?`) table.
  - The engine is naturally aspirated, so there are no boost tables to flag. The 60 kPa line is a judgement call, not a factory number.
- **Export .bin** asks once (listing the changes and flags), fixes the checksum, and saves `jeeptune-edit-<date>-<hash>.bin` plus a
  `.txt` report (base and new SHA-256, changes, flags, every changed cell) to Downloads/JeepTune. Export refuses unless every changed
  byte is a table or scalar byte or the checksum spare byte, and the part number is untouched.
- **Checksum:** the computer adds up bytes 0x00000-0x2B3FF (8-bit) at key-off and compares with the byte at 0x2742. Export changes the
  unused byte at 0x2B3FF so the sum still matches. Logic: `core/.../Checksum.java`, edits `CalEdit.java`, flags `Risk.java`.

## Simulate (test an edit before flashing)

The **Simulate** step compares the edit in progress with stock. It reads the editor's two files and a drive log only.
It never talks to the dongle or the engine computer and never changes a file. One page:

- **What this drive says** (left). Tap **Drive log** and pick a Jeep Dash drive CSV. The log is replayed through the stock and the edited
  Fuel A and Spark A tables. You get: time spent where the edit changes anything; **Lean under load** (fuel cut where the engine ran in open
  loop); **Knock-prone** (timing added at 60 kPa or more, worse when intake air was 140 F or hotter, or at 80 kPa and up); the fuel trim the
  computer logged against the trim it would need with the edit; and how many edited cells the drive never reached. The last log is kept,
  so coming back from the editor replays it against the new edit.
- **Check line.** Under the title the screen says how well the stock tables explain the log (logged injector pulse width against Fuel A,
  logged timing against Spark A). On the Dec 2026 drives Fuel A matched within about 5 to 10 percent.
- **Virtual dyno** (top right). A full-throttle pull for stock (dashed) and the edit (solid): torque, power, 0-60 and the biggest change.
  Any timing or fuel warning for full throttle shows on the left next to it.
- **Where you drove** (bottom right). The rpm x MAP grid: grey = time spent, amber outline = edited cell, red = timing added, blue = fuel
  removed, green = fuel added. Tap a cell for time, change, and logged against predicted trim.

**What is real and what is estimated.** Table values, time in cells, logged trims, intake temperature and the timing or fuel change are
real. Anything tagged **est.** is an educated estimate: the dyno, 0-60, air/fuel numbers, predicted trims and the open/closed loop split.
**Estimates used** on the left lists every assumption (tap to open). The main ones: the stock curve takes its shape from the stock fuel
table and is scaled to the factory rating (345 lb-ft at 3200, 245 hp at 4000); stock full-throttle air/fuel is assumed 12.8:1; best
timing is assumed 28 to 36 degrees; knock is **not** modelled, so a timing gain is only real if the engine does not ping (no knock sensor).
Use the dyno to compare two files, not as a horsepower figure.

Code: `SimLog`, `SimReplay`, `SimDyno`, `SimModel` (all the assumptions in one file) in `:core`, tests in `SimTest`; screen `SimActivity`
with `SimChartView` and `SimMapView` (Canvas, drawn only when data changes).

### Fuel helper (idle and cruise cleanup from your trims)

On the **Simulate** screen, **Fuel helper** reads a Jeep Dash drive log (the last one you loaded there, or tap **Drive log**) and
suggests Fuel A changes cell by cell from the computer's own trims. Nothing is estimated: the number is the log's
short-term plus long-term trim (positive = the computer was adding fuel, so the cell was too lean and gets that percent more).

- **Used:** closed-loop samples only. **Left out:** open loop (MAP 85 kPa or more, or wide throttle), fuel cut, engine under 160 F,
  short-term trim frozen at one value for 8 s or more, throttle/MAP/rpm moving fast, and rows where the trim was only carried forward.
  The top of the screen says how many seconds went where.
- Each sample's time is shared over the four cells around it, the way the computer interpolates. A cell needs 4 s to be listed;
  confidence is **low** under 10 s, **medium** under 25 s, **high** above. Low-confidence cells start unticked. Under 1.5 % is treated as noise.
- Each pass moves a cell at most **5 %**; if more is wanted it says so, so drive again and repeat.
- **Lean flags:** a suggestion that takes fuel out is called out, and above 60 kPa it is marked knock-prone (no knock sensor: listen for ping).
- **Mechanical warning:** if idle trims average 8 % or more off zero (rich idle, low idle vacuum, the cylinder 8 leak), the idle cells start
  unticked and a warning says to find the cause first; tuning over it would hide it.
- **Apply** puts the ticked cells in the editor's working copy (Fuel A only: the code reads Fuel B only while EGR is on, and it never is; undoable there). It never flashes anything.
  After a flash, reset the learned values so the long-term trims relearn.
- Only narrowband trims are used. Wide-open throttle is open loop and needs a wideband; a `wb_afr` log column is read but not used yet.

Code: `FuelHelper` in `:core` (tests in `FuelHelperTest`; set `JEEP_DRIVE_LOG` to run it on a real log); screen `FuelHelperActivity`.

### Tables: help (gestures, pen, tilt, renderer)

**Renderer setting.** The **3D drawn by** button (View, right panel) switches drawing between this app and a web view and remembers the choice. *Native* is the default:
OpenGL ES 3.0 (2.0 if 3.0 is missing) for the 3D surface and Canvas for the grid and slice, with no WebView. *Web* is the older plotly.js
renderer, kept as a fallback (no tilt, no pen card, no Reset view there).

**Numbers.** rpm and counts are whole numbers ("5300 rpm"), kPa whole, degrees 1 decimal, ms 2 decimals.

**3D surface (touch).**
- One finger drag: orbit. Two fingers: twist to roll, pinch to zoom, drag to pan.
- Double-tap: reset the camera (also the **Reset view** button). Tap: select a cell.
- Swipe in from the left or right screen edge: previous / next table. The grid and slice views use the same edge swipe; the grid also pinches and pans.
- The surface is lit and smooth shaded in the theme's colours. **Ghost stock** draws the compare file as a translucent surface; changed cells
  are tinted warm (raised) or cool (lowered) and outlined; **Hit map** colors by log samples. The replay/live dot glows and leaves a ~3 s trail.
- It redraws only when something changes and runs at the display rate (90 fps on the tablet) only while a replay plays, a live dot shows, you touch, or tilt is on.

**Pen (Lenovo Tab Pen / Pen Plus).**
- Hover over the grid, slice or 3D surface: the cell is highlighted and a card shows table, rpm / MAP, value with units, raw, address,
  the log's sample count (if a log is loaded) and stock vs this file (if comparing).
- Barrel button (primary stylus button) or the media keys play/pause; next / previous step the replay forward / back 1 s.
- Pen pressure is read but not used yet (reserved for a future editor).

**Tilt to orbit.** The **Tilt** button orbits the 3D camera as you tilt the tablet, relative to the pose when you switched it on
(game rotation vector sensor; gyroscope if that is missing; "no sensor" if neither). It switches itself off and greys out while the Jeep is
moving: a Jeep Dash LIVE broadcast in the last 5 s, or GPS speed over 5 mph. GPS is used only if location permission is already
granted in Android settings (the app never asks for it).

Definition: `app/src/main/assets/defs/56041519.json` (part 56041519AE). All decoding is in `:core` (`CalImage`, `CalTable`, `ImageDiff`,
`TuneCsv`, `Replay`) with tests on a synthetic image; drawing sits behind `TableRenderer`: `GlRenderer` (native, default; maths for camera, mesh, picking, tilt and the motion gate is in `:core`) or `PlotlyRenderer` (plotly.js bundled in
`app/src/main/assets/viewer/`, no network needed).

## Get the app

Download `jeep-tune.apk` from the newest release: https://github.com/danielrstrickland-cell/jeep-tune/releases/latest
Every push to `main` builds and publishes a new release (`tune-<build>`).

## Build

GitHub Actions runs `gradle :core:runCoreTests :app:assembleDebug`. Core tests (no Android needed):
`gradle :core:runCoreTests`.

## Jeep Flasher (Windows, Mongoose cable): help

A small Windows program in `windows/`, separate from the tablet app. It reads the engine computer through a Drew Technologies
Mongoose SCI cable (any J2534 cable that supports Chrysler SCI should work), checks the read, and can write the computer back.
**Writing is gated and, on a real cable, stays locked until its protocol has been confirmed for 56041519AE** (see the Write page
and "Not proven" below). The read path never asks the cable for a programming voltage.

**Get it.** Each push to a `batch-*` branch builds `JeepFlasher.exe` (GitHub > Actions > "Build Jeep Flasher (Windows)" > the run >
Artifacts > JeepFlasher). One file, nothing to install. Windows 10 or 11. It is a 32-bit program on purpose, because the cable's
driver is 32-bit. The same run saves a picture of every wizard page (artifact `wizard-pages`).

**Before you start.** Install the Mongoose driver from Drew Technologies / Opus IVS. Plug the cable into the laptop and the Jeep.
Key ON, engine OFF. Laptop on its charger; a battery charger on the Jeep is a good idea for the long read.

**The wizard (Windows 2000/XP style, Back / Next).**
1. **Welcome.**
2. **Choose the cable.** Lists the J2534 cable drivers installed on the PC and picks the Mongoose. Pins: SCI A engine (6 and 7) is
   the default; SCI B (12 and 7) is there in case a link test fails.
3. **Connect and identify.** Opens the cable at the slow SCI speed, shows cable version and battery volts, and reads the 4 part-number
   bytes (flash 0x273F) twice. It shows "56041519" for the 5.9 computer and says so when it is a different one (the spare).
   Every request and answer is shown; **Save log...** writes them to a text file to send in when something is off.
   An answer is only accepted if it repeats the address that was asked for; a bare value is refused.
4. **Read.** One button does the whole job: a speed test, the full read with the fastest method that read correctly, then the check.
   The speed test (a few minutes) starts from the settings that won on the Jeep, tries faster ones on 256 fixed addresses and shows
   each one's speed. A method that gives a wrong byte, or that makes a request arrive incomplete, is not used. If a method starts failing during the read, a slower one takes over.
   **Backup file...** (optional) picks your dongle backup: every byte is compared with it as it comes in, and a byte that differs is
   read twice more. The file is only compared, never copied from. If the cable or key drops out, the wizard keeps trying to
   connect again for up to 30 minutes and carries on, at most 10 times in one run. Below 12.0 V for about 30 seconds it saves and
   stops. The key stays ON then and keeps draining the battery, so a long read needs a charger on the Jeep. Below the bar, once a second: what it is doing, speed, time left (measured),
   last reply, repeats, Jeep volts (read every 10 seconds), and how busy and how fast the laptop's processor is. At the end a large **results** screen shows it all for one photo.
   The log saves itself next to the program (or in the save folder).
   All 256 KB are read one byte at a time with SCI command 26 (the same command Jeep Tune used for the stock backup), 3 tries per
   byte. A request always goes to the cable as one message, never byte by byte. After a missed answer the line stays silent for 2 seconds,
   so the computer drops a half-received request, and three `00` bytes check that it is idle (56041519AE code, 0x0C958 and 0x12E06).
   Saved to `Documents\JeepFlasher\pcm-<part>-read.bin`; if Windows reports no Documents folder, to a `JeepFlasher` folder beside the
   program. The page shows the full path. An unfinished read beside an older copy of the program is found and continued. Progress is kept in a `.part` file every 256 bytes: Stop, a pulled
   cable or a closed lid all resume where they stopped, after checking that the last saved bytes still match the computer.
   The laptop is kept awake while it reads.
5. **Verify.** SHA-256 against the verified stock backup of 56041519AE (`2d3c2ff4...c88b`), part number, checksum (8-bit sum of
   0x00000-0x2B3FF must equal the byte at 0x2742; proven for 56041519 only, shown as "not a verdict" for other part numbers), and
   whether the top quarter is blank. **Compare with a file...** lists differing bytes against any .bin.
   A read counts as verified when it equals the stock backup, or when **Read again to confirm** gives a second full read that matches
   the first byte for byte.
6. **Write.** Choose the image to write; the page shows the checks and will not arm until they all pass: the computer plugged in
   has a verified backup, the image's part number matches it, the image passes the checksum, the battery is healthy, and you type
   `WRITE <part number>`. It also shows how many bytes the image changes vs the backup. When armed, the write enters bootstrap,
   unlocks, uploads the worker kernel, erases, writes all 256 KB in blocks (a `.journal` lets an interrupted write resume), then
   reads the whole flash back and proves it matches byte for byte. **On a real cable it stays blocked while any protocol value is
   unconfirmed** — so today it runs only against the simulated computer in the tests. First real write is planned for the spare
   computer with a stock image.

**Read speed.** On the first real run (Dec 24, Latitude D610) the Mongoose needed about 340 ms per byte. On Dec 25
the same laptop needed 714 ms per byte the old way and 113 ms in the test with shorter cable timers (T1, T2, T5 = 10, T3 = 20). Requests are never queued: if a byte got lost, address
bytes of the next queued request could reach the computer as commands, and some of its commands write memory.

**Not confirmed for 56041519AE (write) — these are placeholders from the SBEC3/ChryslerScanner reference, all in
`Flasher.Core/SciProgramming.cs`, and each blocks a real write until checked against a real bootstrap-mode capture:** the
bootstrap entry (voltages, hello/ping/pong, baud), the seed/key unlock, the RAM worker kernel (binary + its load/run commands, and
the kernel is not in this repo), and the erase/write/read-back worker commands. Passing the simulated tests is **not** a
confirmation — the simulator was built from the same guesses.

**For developers.** `windows/Flasher.Core` holds the logic (no UI): read path (`Pcm`, `ReadJob`, `ImageCheck`) and write path
(`ProgProtocol` holds every unconfirmed value and its confirm flag, `SciProgrammer` the transport, `WriteGate`/`WriteJob` the
safety gates and orchestration). `windows/Flasher.Tests` runs it all against a simulated cable and computer, including a full
write + read-back round-trip and an interrupt-and-resume: `dotnet run --project windows/Flasher.Tests`. Set `JEEP_STOCK_BIN` to the
real stock file to test against it. Never commit a .bin or the worker kernel.
