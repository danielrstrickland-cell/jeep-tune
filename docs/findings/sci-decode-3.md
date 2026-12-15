# JTEC 56041519AE — SCI decode round 3 (A/D bank, trans temp / governor, checksum, idle/cells, injector)

Third pass over the stock flash (same image as round 2). Re-traces the raw A/D path, the transmission
temperature question, command 35 vs 26, the adaptive-cell grid, and the injector math. Confirmed = seen in
code; Likely = strong inference. RAM offsets are relative to Z (`$8000`). Builds on `sci-decode-2.md`.

The SCI dispatcher table (round 2) is indexed by **command − 0x10**: index 0x04 = cmd 0x14 (`0xCFAE`),
index 0x16 = cmd **0x26** (`0xDDE6`), index 0x25 = cmd 0x35 (`0xECDA`). Param-count table `0x0EDD8`
(`00`=none, `20`=1, `30`=2, `38`=2+block). Handlers from `0x0EDFF`.

---

## 1. Transmission temperature — corrected verdict

**There is no transmission-fluid-temperature read in this code.** What the 24xxx (shift/governor) block
actually implements is a **governor-pressure closed loop** with a coolant-derived temperature *model* used
only for pressure compensation. Trace (0x24002–0x24308, 0x239xx):

- `$4A0` (F4 id **9b**) and `$49E`/`$49F` (ids 9a) = a **temperature estimate from coolant** `$A8`/`$A9`
  through transfer table **0xA36A** (`°C = A−64`). On a sensor-range or default condition (cal bits in
  `$80A`/`$80B`, flag `$516` bit `$04`) it is forced from coolant defaults `$9042`/`$9043`. **It is a model,
  not a sensor.** Confirmed.
- A **real analog channel `$4A`** is sampled (slow A/D scan, from ASIC result reg `$773A`, see §2) and it has
  a proper **out-of-range diagnostic**: `0x193D8` compares `$4A` against cals `$1207` (low) / `$1208` (high)
  and sets fault bits `$08`/`$80`. A modelled quantity would not be range-checked — so `$4A` is a genuine
  sensor input. **This is the governor-pressure transducer**, which on the 46RE is the same sender assembly
  that also carries the trans-temp thermistor — but **the code uses `$4A` as the pressure feedback, not a
  separate temperature pin.** Confirmed (sensor), Likely (physical identity = governor pressure).
- Governor-pressure loop (0x2423C, 0x24246): `$48A = $4A − $81F` (error), then temperature-compensated by
  table **0xA1D6**`[$49E]`; `$470` = solenoid duty → `$7926`. So:
  - `$4A`  = governor pressure **actual** (raw sensor, 8-bit)
  - `$81F` = governor pressure **desired/target** (0x241E8: `max(0xA37D[$49E] model, $4A, floor cal $A074=6)`)
  - `$48B` = governor pressure actual **scaled** (0x23962: `0xA3D0[$96]`)
  - `$48A` = pressure **error** (temp-compensated)

**How the dash reads governor pressure (not in F4, use command 14):**

| inner request | returns | meaning | conf |
|---|---|---|---|
| `14 52` | `$81F` | governor pressure **target** | Confirmed |
| `14 53` | `$48B` | governor pressure **actual** (scaled) | Confirmed |
| `14 54` | `$48A` | governor pressure **error** | Confirmed |
| `14 25` | `$4A0` | temp estimate (coolant model, A−64 °C) | Confirmed |
| `14 26` | `$49E` | temp working copy | Confirmed |

So for a "trans temp" gauge the only number available is the **coolant-based model** `$4A0` (F4 id 9b,
`A−64 °C`). Label it "Trans Temp (modeled)" — there is no measured TFT on this PCM. The governor pressure
actual/target/error are new, genuinely useful trans data for the dash (command 14, read-only, ungated).

Scaling of `$4A`/`$81F` as pressure (psi) is not derivable from flash alone; a bench reading at a known
pressure is needed to set the slope. Raw units for now.

---

## 2. Raw A/D bank — what each slot really is

The analog results come off the custom ASIC. The converter writes result registers `$7710`, `$7712`, and
`$7734`–`$773E`; firmware copies them into RAM in **two different scans** (the mux routes different physical
pins to the same result register per scan):

- **Fast scan** (0x21270, 0x298xx): `$32←$7710`, `$34←$7712`, `$36←$7734`, `$38←$7736`, `$3A←$7738`,
  `$3C←$773A`, `$3E←$773C`, `$40←$773E`.
- **Slow/alt scan** (0x20F00, 0x29940): `$32←$7710`, `$34←$7712`, `$44←$7734`, `$46←$7736`, `$48←$7738`,
  `$4A←$773A`, `$4C←$773C`, `$4E←$773E`.

Sensor identity by who reads each slot (temps via table `$0410`, volts = `raw>>2` then `A*5/255 V`):

| RAM | sensor | evidence | → volts id | → eng value | conf |
|---|---|---|---|---|---|
| $32 | **IAT** (intake air temp) | 0x280E6: `$32>>2→$367`, table `$0410`→`$A7` | 1d ($367) | 1e `$A7` A−64 °C | Confirmed |
| $34 | **Coolant** | 0x2816A: `$34>>2→$366`, table→`$A8` | 15 ($366) | 16 `$A8` A−64 °C | Confirmed |
| $36 | **TPS** (throttle) | throttle % readers 0x148A8/0x18FF4 | 12 ($36) | `$AE` calc TPS | Confirmed |
| $38 | **O2 upstream bank 1** | 0x17826 vs cal `$7D99` (rich/lean) | 1b ($38) | — | Confirmed |
| $3A | **O2 upstream bank 2** | 0x17874 (gated cal `$270A` bit `$20`) | — | — | Confirmed |
| $3C | **O2 downstream bank 1** | 0x17830 | 48/3f ($3C) | — | Confirmed |
| $3E | **O2 downstream bank 2** | 0x1787E | — | — | Confirmed |
| $40 | **O2 5th / rear** | 0x26ADA (gated `$270A` bit `$08`) | — | — | Likely |
| $44 | **governor / trans shift input** | 0x22A7E w/ `$8603`,cal `$3F4B/$3F4C`,`$603` | — | — | Likely |
| $46 | **MAP** | 0x12A38 writes; `>>2→$9D`×0.412 kPa | 17 ($46) | 18 `$9D` kPa | Confirmed |
| $48 | **battery/ambient aux** | 0x191AE vs `$11ED`; 0x1258A table `$3243` | — | — | Likely |
| $4A | **governor pressure actual** | §1; range-check 0x193D8 vs `$1207/$1208` | — | 14 53 `$48B` | Confirmed |
| $4C | **knock sensor** | 0x195FE vs cal `$210A`, feeds `$8A2/$8A3` | 1f ($4C) | — | Confirmed |
| $4E | **fuel-level sender** | 0x20F9E: `$4E × cal $213A → $6CE` | — | de `$6CE` | Confirmed |

`$0F` id = `$174` battery voltage (`A*0.0625 V`) comes from a dedicated channel, not this mux.

### Correction to round 2: `$820–$837` are NOT sensor volts
The block copied at 0x20322–0x20380 is **`lded $7DAF` / `lded $7DB3`** — the high-speed **timer/frequency
capture** registers (CTM/TPU), replicated into `$820/$822…$836` and gated by cylinder-config cal `$2707`
(`0x08`/`0x10`). These are 16-bit **raw counts** (crank/cam period or knock-window integration per cylinder
event), *not* analog sensor voltages. F4 ids **4f–60** and **bb–c6** (`$820–$837`) therefore decode as raw
timer counts with no volts formula. Downgrade the round-2 "raw A/D volts" guess. **Confirmed (source regs),
Likely (per-cylinder meaning).**

---

## 3. Command 35 vs 26 — checksum / backup compare

### Command 35 (0xECDA) = EEPROM signature only — NOT flash
- `35 01`: reads serial-EEPROM mirror word `$790A` → `$34D`, emits 3 reply bytes (`$34D` hi, `$34D+$34E`,
  `+0x36`), folds `$34D = ($34D<<2) + $085D`.
- `35 02`: same on `$790A`→`$34F`, more mixing (`eor $085F`, `add $0861/$0863`, rotate), rolling into `$34F`.
- It only touches the **SPI EEPROM** area (serial#/odometer/VIN mirror), **never flash**. So there is **no
  SCI command that returns a checksum of the program/calibration flash.** (The PCM runs an internal flash
  checksum at boot — see `checksum-loop-scan.txt` — but it is not exposed over SCI.)

### Command 26 (0xDDE6) = arbitrary memory read — the one to use (Confirmed)
Param type `0x38` (2+block): inner request **`26 <bank> <addr_hi> <addr_lo>`**.
- `$355` = bank (`tbxk`), `$356:$357` = 16-bit address (X), reply = 1 byte `D[bank<<16 | addr]`.
- `bank 0–3` ⇒ 20-bit address **0..0x3FFFF** → reads the **entire 256 KB flash** (and bank-0 RAM/regs).
- `bank 0x0F` ⇒ address clamped to **`$8000..$8A4B`** = RAM only (safe RAM peek).
- Read-only. This is what Jeep Tune uses.

**Dash checksum/verify strategy:** walk flash in ranges with `26 bank hi lo` and CRC/sum the bytes, compare
to the backup `.bin`. **Quick spot-compare:** read a few known cal bytes (e.g. rev-limit word `0x3A78`,
part-number BCD, idle cals) via `26` and diff against the file — detects an unexpected reflash in a few
packets without reading all 256 KB. (Reads only; never pair this with any write command.)

---

## 4. Idle control + adaptive cells

Confirmed (round 2) and re-verified:
- **`37` `$690`** = commanded IAC steps (motor target). **`3e` `$811`** = actual IAC steps.
- **`35/36` `$121`** = target idle (word, `AB/8 rpm`). Set by idle governor and by `19 <n>` (n·8 rpm).
- **`4a` `$2A4`** = closed-loop timer (`A*0.0535 min`). **`4b/4c` `$98`** = time since start (word,
  `AB*0.000209 min`). (round-2 decodes, Confirmed in update code.)

### Adaptive fuel cell (`43` = `$938`) grid, so the dash can label cells
Cell select at 0x289F0 / 0x294A4 (Confirmed):
- `$938` is decomposed `idiv 3`: **`$E3 = cell // 3` = MAP row**, **`$E5 = cell % 3` = RPM column** → the
  grid is **3 RPM columns × N MAP rows**.
- **MAP breakpoints**: table **`0x366E`** = `57 74 91 af cc` (5 bpts → 6 rows). As kPa (`×0.412`):
  ≈ **36, 48, 60, 72, 84 kPa**. Hysteresis add `cal 0x3673 = 0x04`. Compared against MAP `$9D`.
- **RPM breakpoints**: table **`0x3674`** (`2a 38 …`) compared against rpm high-byte `$5C`; hysteresis add
  `cal 0x3676 = 0x02`. 2 bpts → 3 columns (≈ low / mid / high rpm; byte×32 ≈ 1340 / 1790 rpm boundaries,
  Likely).
- So **cell N → (MAP row = N/3, RPM col = N%3)**; the dash can print e.g. "cell 7 = row 2 (60–72 kPa) ×
  col 1 (mid rpm)". The learned-trim array lives in the `0x8901–0x8938` block (cleared by `23 02`).

---

## 5. Injector

- **`27/28` `$2B8`** = injector pulse width (word). Final value built at 0x11AA2: a 16-bit timer count
  (`E`) × global fuel-trim cal **`$2B86 = 0x8000`** (unity, `0x8000/0x10000 = ×1.0`) then shifted. The
  `$2BA` pair (`29`) is the second-bank/alternate pulse. The round-2 `AB/256 ms` decode is a reasonable
  display scale but the true tick→ms factor is the ASIC timer clock (not a flash constant); treat ms as
  **Likely**, counts as **Confirmed**.
- **Injector flow constant:** there is **no standalone lb/hr or cc/min scalar** in the cal. The injector
  size is baked into the **base-fuel VE/airflow table at `0x3476`** (4-byte entries, indexed by load cell
  `$2E6`, divided by rpm `$5C` at 0x11C40) together with the slope/offset cals `0x3472`/`0x3482`/`0x3473`
  and the unity trim `$2B86`. You cannot read "19 lb/hr" from this image; injector sizing is implicit in
  table `0x3476`. **Confirmed (no scalar).**

---

## Dash-usable additions (safe reads, this round)

| purpose | inner request | decode | conf |
|---|---|---|---|
| governor pressure target | `14 52` | `$81F` (raw, slope TBD) | Confirmed |
| governor pressure actual | `14 53` | `$48B` (raw, slope TBD) | Confirmed |
| governor pressure error | `14 54` | `$48A` signed | Confirmed |
| trans temp (modeled only) | `f4 9b` | `$4A0`, `A−64 °C` from coolant | Confirmed |
| read any flash/RAM byte | `26 bank hi lo` | `D[bank<<16\|addr]`, bank 0–3 flash, 0F RAM | Confirmed |
| EEPROM signature | `35 01` / `35 02` | 3-byte EEPROM checksum (not flash) | Confirmed |

No new write paths. Governor-pressure actual/target and the flash-read verify are the main wins; the
"trans temp" the owner wanted is only a coolant model on this PCM.
