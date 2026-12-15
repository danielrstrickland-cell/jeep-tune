# JTEC 56041519AE — SCI decode round 2 (from the disassembly, 2026-12-15)

Second pass over the stock flash (SHA-256 `2d3c2ff4…c88b`). Builds on `sci-commands.md`. Dispatcher at
0x0C958, cmd byte kept in RAM `$63`, result byte is sent by the TX helper `0x0EC40` (busy-waits SCI
TDRE at `$7C0C`, writes `$7C0E`). `0x0EC56` = finish/ack, `0x0EC2C` = refuse-while-cranking,
`0x0CE96` = not-supported.

All "request" columns show the **inner SCI bytes**. On the wire the dash wraps them as
`61 04 00 <len> <inner> 01` through the dongle (see jeep-dash `protocol-notes.md`). Confirmed = seen in
code; Likely = strong inference.

Addresses are RAM offsets relative to Z (`$8000` base); the SCI engine addresses them as shown.

---

## 1. F4 live-data table (handler path 0x0CB5A / pointer table 0x0EE4D)

The dispatcher for table selectors F2–FE is at **0x0CB5A**. F4 (`$63`=F4) latches the table and then each
read `F4 <id>` indexes a 16-bit **pointer table at 0x0EE4D** (`id-1` → 2-byte RAM address) and returns the
byte at that address. So **F4 id = an index, 0x0EE4D[id] = the RAM address, width 1 unless a value is a word**
(the next id then points at address+1 and is only read as the low half). ids `00` and `f0`–`ff` are table
selectors, never data (matches `Protocols.allowed`). The complete id→RAM map with names and decodes is in
`docs/findings/f4-id-map.json` (239 entries, 66 named). Confirmed highlights:

| id | RAM | decode | notes |
|---|---|---|---|
| 0a/0b | $5C | AB/8 rpm | engine speed (word) |
| 0c/0d | $13A | AB/64 mph | vehicle speed (word) |
| 16 | $A8 | A−64 °C | coolant |
| 18 | $9D | A*0.412 kPa | MAP |
| 1e | $A7 | A−64 °C | IAT |
| 27/28 | $2B8 | AB/256 ms | injector pulse width (word) |
| 2b | $285 | signed A*0.196 % | LTFT |
| 2f | $449 | signed A*0.5° | spark advance |
| 35/36 | $121 | AB/8 rpm | target idle (word) |
| 37 | $690 | A | commanded IAC steps |
| 3a | $360 | A*0.0625 V | charging target |
| 3e | $811 | A | actual IAC steps |
| 43 | $938 | A | active adaptive-fuel cell |
| 44 | $293 | signed A*0.196 % | STFT |
| e3 | $8BA | A*100/255 % | engine load |

### The specific ones asked about
- **knock retard (id 30 → $4D5):** **there is no knock-retard value in F4.** `$4D5` is written only by
  `com $4D5` (0x1E86A, flips every pass) and `bset $4D5,#$F0` (0x20E86). So it alternates **0F ↔ F0** — a
  toggling placeholder, exactly as the capture saw. ids 31,32,33,34,38,39,61,92,93,a6,a7,e7,e9,ea,eb,ef all
  point at this same `$4D5` toggle → they are all dead/placeholder slots. **Confirmed.**
- **transmission temp (id 9b → $4A0):** not a sensor. `$4A0` is computed from coolant `$A8` through transfer
  table **0xA36A** (0x24062/0x2407E/0x240D2). It is an estimated temperature (°C = A−64). Treat as modelled,
  not measured. **Likely.** (id 9a → `$49F` is a related coolant working copy.)
- **gear / TCC (id d6 → $3D3, id d4 → $605):** `$3D3` is a bit field: bit `$40` = engine-running flag (set
  1CDD8/21938, the override guard), bits `$20/$01/$80` set in the shift/TCC code (1D06E, 2713C…). `$605` is
  the trans solenoid/shift state field (22B70-area shift code). No single "gear number" byte is exported;
  gear must be inferred from these bit fields. **Likely.**
- **governor pressure:** the governor-pressure solenoid duty is computed in the shift block 0x22C90–0x23580
  into `$5E9` (= id **3b**, shared with cruise set speed scaling — ambiguous). No dedicated clean
  governor-pressure F4 id was confirmed; do not rely on one.
- **per-cylinder misfire counters:** the live misfire working table is RAM **0x893C–0x89BC** (128 B, cleared
  at 0x0D040/0x0D0F / command 23). Command **2F** reads it per cylinder (below). F4 ids a8–b3 ($911–$931) and
  62–6d ($901–$90C) mirror parts of it but were not individually confirmed as counters. **Likely.**
- **cam/crank sync:** crank-pulse-seen = `$D3` bit `$10` (set in crank IRQ 0x2A2F2). Cam/sync misc bits in
  `$A1A` (id e8) and `$808`. No clean "in sync" boolean id confirmed.
- **fan relay / fan temps:** **none found.** Consistent with the earlier finding that the radiator fan is not
  PCM-controlled on this truck. The 0x3EA7–0x3EB4 hysteresis block (0x17A70) is a closed-loop/O2 enable
  window (coolant/air thresholds), not a fan control. No fan on/off cal temps exist in this image.
- **switches (0e,3c,4e,60,7a,7b,8e,ee):** bit/working fields, see map. 0e=$110 (main input word: run/crank,
  PN, brake, A/C request), 3c=$10C (sensor-fault & loop flags), 4e=$2DE, 8d=$10D, 8e=$41C (word). The 4f–60
  and bb–c6 slots ($820–$836) are a raw second A/D channel bank copied in one block at 0x20300 (lded from the
  ADC result regs `$7DAF/$7DB3`) — raw sensor volts, **Likely**.
- **fuel level/used (df,e0):** de=$6CE is the fuel-sender volts (confirmed); df=$4CF and e0=$513 are
  fuel-level/working bytes, **Likely**. The PCM reports no gallons; the dash still computes fuel use itself.
- **idle target:** id 35/36 = `$121` (word, /8 rpm), written by the idle governor and by commands 19/21.
- **adaptive memory cells:** active cell id = `$938` (id 43). The adaptive array is the RAM block
  0x893C-region cleared by command 23.

---

## 2. Commands 14, 21, 1A, 22, 24, 27, 28, 29, 2A, 2B, 2C, 2D, 2E, 2F, 35

Parameter counts come from table 0x0EDD8 (`00`=none, `20`=1, `30`=2, `38`=2+block). Handlers from 0x0EDFF.

| Cmd | Handler | Params | What it does | Writes? | Guards |
|---|---|---|---|---|---|
| **14** | 0xCFAE | 1 | Diagnostic single-value read. id 01–3f indexes addr table 0xF487 (returns a RAM byte, e.g. 14 16=$A8 coolant), id 40–69 indexes compute-handler table 0xF505 (e.g. 14 46=throttle % via 0x0E198, 14 42/43/4c=switch-diag codes A0/B1 vs cal 0x344D/0x344E). | read only | none |
| **1A** | 0xD2CE | 1 | Switch/input-state read. 01→$110, 02→$35F, 03→$109, 04→$10A, 05→nothing. | read only | none |
| **21** | 0xD31C | 1 | "Fix timing / idle" mode for timing-light checks. 01 sets `$10E` bit `$80`; 10 sets bit `$40` and loads `$121` from cal 0x1215. Clears both on any other value. | RAM flag only | refuses (02) if engine running (`$DB` bit7), (03) if in park/neutral logic; returns echo on ok |
| **22** | 0xD3DC | 1 | Read a fixed 16-bit parameter. 01→2 bytes at $5C(rpm), 02→$2B8(inj), 03→$690, 04→$2BA. | read only | none |
| **24** | 0xD578 | 1 | Guarded learn/burn. param 0x64–0xBD only; sets `$356`=~param and queues a scheduled write via 0x17B74 with table 0x8355. | **writes (scheduler/EEPROM path)** | `$8A8` bit7 (01 refuse), `$D6` bit6 engine-running (02), speed `$A6`≠0 (03), out-of-range (04). **Treat as unsafe.** |
| **27** | 0xDE18 | 2+ | Indexed RAM read through pointer array 0x093C (id×2 → RAM addr in 0x0D80-range), returns that byte. | read only | refuse (F1) unless `$10E` bit `$10` set; (F0)/(E2) edge cases |
| **28** | 0xDE90 | 2 | **Indexed RAM/adaptive WRITE.** Same 0x093C pointer, value in `$357`; only addresses whose pointer−0x0D80 ∈ 0..0x47 (adaptive-cell window) are writable, via scheduler 0x10028. Sets `$12D` bit `$10`. | **writes RAM** | engine stopped (`$E9`≥9 → refuse), pointer range |
| **29** | 0xDF16 | 2+ | **Direct RAM byte WRITE** at `$8000+id`, value `$357`; returns E5 ok / F1 refuse. | **writes RAM** | only if `$10E` bit `$10` is set first (unlocked by cmd 2C / 28 path) |
| **2A** | 0xDF4E | 1 | Named-value read: picks pointer table 0xFA0D or 0xFA4B (by `$369`==0x55), returns a pointed byte. | read only | id 1–0x1F range |
| **2B** | 0xDF88 | none | Reads the EEPROM/SPI mirror word `$790A` and derived bytes (serial/odometer area). | read only | none |
| **2C** | 0xDFBC | 2+ | **Security / unlock (seed-key).** Compares supplied bytes against `$34D/$34F` challenge; on match sets `$10E` bit `$10` (enables 28/29 writes) or `$721` bit `$08`. Returns 01 ok / 02 fail / 03. | unlock flag | compares seed; needs `$98` (run-time) counter match |
| **2D** | 0xE052 | 2 | Structured read via table 0xF559 (11 pointers), returns an id byte + a pointed data byte. | read only | id range |
| **2E** | 0xE09C | none | Returns the **count of cylinders with active misfire** (walks 0x893C table, 0x0E0AC loop). | read only | none |
| **2F** | 0xE100 | 1 | **Per-cylinder misfire read** from 0x893C table: even param → high nibble, odd → low nibble of the cyl byte, masked by the `$80/$08` valid bits. | read only | none |
| **35** | 0xECDA | 1 | EEPROM verify/signature. 01 and 02 fold the `$790A` EEPROM words into a rolling checksum (`$34D/$34F`). | read only | none |

Key safety note: **28, 29 write RAM and 24 queues a scheduler/EEPROM write; 2C is the seed-key gate that
unlocks 28/29.** The dash should never send 24/28/29/2C. 14/1A/21/22/2A/2B/2D/2E/2F/35 are safe reads (21
only flips a RAM timing-mode flag and is engine-off-guarded).

---

## 3. Command 19 — set idle (handler 0xD278)

- `19 <n>` (1 param). Target idle rpm is set as `$121 = n*64` (ldaa `$355`; clrb; lsrd; lsrd → n·64), and
  since id 35/36 = `$121`/8 rpm, **commanded idle = n·8 rpm** (so n=0x64→800 rpm, n=0xE1→1800 rpm).
- Sets timeout `$347 = 0x40` (64 task passes) and flag `$12D` bit `$20`. Each service pass decrements `$347`;
  at 0 it clears bit `$20` and the governor resumes normal target. So it **reverts on its own** after the
  timeout and also at key-off (all `$12D`/`$34x` cleared on reset path 0x0C872).
- Guards: aborts/reverts if engine not running (`$DB` bit7), or if cal 0x270B bit7 set / `$110` bit `$40`
  (park-neutral / brake logic). No explicit rpm clamp beyond the 8-bit n → 2040 rpm max.

---

## 4. Command 23 — reset memory (handler 0xD41C, param = sub-function)

| sub | clears | guard |
|---|---|---|
| 01 | → jumps to the full key-off clear 0x0D006 (misfire 0x893C table, 0x8888 block, A1E/A1F/A20, etc.) | — |
| 02 | **learned fuel trim**: `$285`, `$287`, and the whole 0x8901–0x8938 adaptive block | — |
| 03 | `$811`=cal 0x0815, sets `$810` bit `$08` (reset IAC/idle-air learn) | — |
| 04 | `$803` = cal 0x2611 | — |
| 05 | `$34E`/`$34C` state | — |
| 07 | `$2DE`, `$A22`, `$A23` (a monitor/readiness group) | — |
| 08 | `$A19` | — |
| 0F | starts a longer async clear (sets `$89A`, drives `$7C0C` reset) | — |
| 13 | sets `$721` bit `$40` if bit `$08` already set | — |
| ≥0x14 | returns `01` (refused) | — |
| any | returns `00` if cranking (`$D3` bit `$10`) | crank flag |

So **23 02** = reset learned fuel trim (STFT/LTFT adaptive), **23 03** = reset idle-air learn — these match
the jeep-dash notes. 23 01 is the broad reset.

---

## 5. Command 25 overrides — items 04, 0F, 10, 11, 12, 13 (handler 0xD5F0)

`25 ii vv`: vv 00 release, 01 on, 02 off; a refusal is answered with `~vv`. Timeout counter in `$35B`,
per-item. The handler is a per-item state machine (0x0D648…).

| ii | drives | vv meaning | timeout | guard |
|---|---|---|---|---|
| 04 | injector-group / contribution item (bsr 0x0D67C) sets `$6B2` command byte, scheduled | 01/02 set value | 0x1E (30) | engine running `$E9`≥9 |
| 0F | **ASD / fuel-pump relay hold** (0x0D882): sets `$12D` bit `$80`, clears `$690`, long run | 01 on | **0x01A4 (420)** | run-permit check 0xDDC8 (`$DB`/`$270B`/`$110`) |
| 10 | injector-contribution / cut window (0x0D8BE, uses $0A5C/$0A5E), writes injector-group command | 01/02 | — | guard 0xDD42 (coolant/speed) + `$737` busy |
| 11 | injector-contribution variant (0x0D92C) gated by rpm window 0xDD7C ($0868/$086A limits, $0174 vs $086C) | 01/02 | — | rpm window + `$E9`≥9 |
| 12 | **O2-heater / `$89A` toggle test** (0x0D9B0): `com $89A`, then forces SCI special reply and jumps to 0x21D68 | 01/02 | — | — |
| 13 | **governor-pressure / shift-solenoid override** (0x0D9CE): sets `$12E` bit `$04/$08`, `$35B`=0x01A4 | 01/02 | 0x01A4 (420) | **cal 0x70B3 bit `$10` must be set** (option-enabled) |

(For reference the rest: 01 purge, 05–0E injectors 1–10 via `$180`/`$17F` disable bits, 14/15/16 EGR/other
solenoids writing `$470`+`$7926`, 17 a 600-count item, 18 `$514` bit8, 19 a dual-output item gated by
0x70B3 bit `$10` with coolant `$8428` and ≥6 cyl events, 1A `$6E7` bit `$04` vs speed cal 0x214A.)

All override "on" states queue a timer-output change through 0x10028 → the TPU compare regs `$7D22-$7D46`
(real injector/coil/relay drivers) — i.e. **these genuinely move outputs**; each self-expires via `$35B`.

---

## 6. Command 13 actuator modes (handler 0xCF20, table 0xF3E7, 0x45 entries)

Mode → handler (from 0xF3E7). `04d5`/`ec2c` entries are refuse/no-op. Running test is stopped by the crank
flag (`$D3` bit `$10`) so all are engine-off. Answer `13 <mode> <mode>` when accepted.

| mode(s) | handler | drives |
|---|---|---|
| 0C | e5da | set `$570` bits `$18/$08` + `$7A41` bit `$20` — an output relay/solenoid group (likely EGR/solenoid) |
| 0D | e620 | timer item 0x86 with `$10E` bit20 — cycles an output (purge/EVAP cycle) |
| 0E | e67c | timer item 0x86/06 with `$10B` bit40 — coil/output pulse |
| 0F | e6bc | `$10B`/`$10C` bit80 relay toggle (gated by cal 0x270B bit7) |
| 10 | e6fc | `$D0` bit `$10` output on/off via timer item 0x38 |
| 14 | e760 | runs a table sweep (0xF471 list of sub-handlers) — a grouped self-test |
| 15 | e79e | `$10C` bit `$02` output toggle |
| 16 | e7d0 | `$10B` bit80 + `$570` bit `$20` (gated cal 0x270B bit7) |
| 17 | e810 | `$10C` bit80 (needs cal 0x270B bit7 set) |
| 1A | e848 | `$570` bit `$10` + `$7A41` bit `$20` output |
| 1B | e882 | `$570` bit `$08` + `$7A41` bit `$20` output |
| 1C | e8bc | timer item 0x60/64 (`$2D`) — a dwell/relay with on/off |
| 28 | e900 | `$10D` bit `$04` (gated cal 0x2708 bit `$40`) — speedo/output |
| 29 | e942 | `$10D` bit `$01` (gated cal 0x2708 bit `$40`) |
| 2C | e984 | `$7A41` bit `$20` toggle |
| 2E | e9b6 | `$10C`/`$10D` bit40/01 (gated cal 0x2709 bits) — tach/output |
| 2F | ea00 | `$10C`/`$10D` bit40/01 variant (gated cal 0x2709) |
| 32 | ea4e | timer item 0x60/64 with `$DC` bit `$02` (gated cal 0x2707 bit `$02`) |
| 33 | ea86 | `$690` inc/dec stepping (IAC step test) + `$570` bit40 |
| 3B | eace | `$570` bit `$40` toggle |
| 3C | eaea | `$10C` bit `$08` toggle |
| 3D | eb06 | `$570` bit `$40` (gated cal 0x70B3 bit `$10`) |
| 40 | eb3e | `$10B` bit40/80 relay pair |
| 41 | eb72 | `$10C` bit `$08` (gated cal 0x270B bit7) |
| 43 | ebaa | `$10B`/`$10C` bit80 + `$570` bit `$20` (gated cal 0x270B bit7) |
| 44 | ebf4 | `$570` bit `$20` (gated cal 0x2707 bit `$02`) |

(01-03/23-24 coils, 04-06/1D-1F/25-26/30-31 injectors, 07 IAC, 08 fan, 09 A/C, 0A ASD, 0B purge, 33 fuel
pump — as in sci-commands.md.) Exact wire labels for the solenoid groups above need a bench loopback to
confirm; the RAM/port bit each one drives is listed so it can be watched while toggling.

---

## 7. Calibration items useful for the dash (confirmed values, this image)

| item | addr | value | meaning |
|---|---|---|---|
| Rev limit (fuel cut) | 0x3A78 u16 | 0xA5A0 = 42400 → /8 = **5300 rpm** | spark/fuel rev limiter |
| Rev-limit resume | 0x3A76 u16 | 0x0C80 = 3200 → /8 = 400 rpm hysteresis | |
| Idle target vs coolant | 0x3AC8 / 0x3ADB | raw×8 rpm (800 cold → 704 warm; B 896 hot) | from round 1 |
| Idle-learn min coolant | 0x8428 | 0x00 | gate for idle-air adapt |
| Switch-diag V thresholds | 0x344D / 0x344E | 0x1D / 0x12 | low/high volt limits for 14-command diag codes A0/B1 |
| A/C-cutout speed | 0x214A u16 | 0x0217 | WOT/speed A/C cut |
| Cylinder/engine config | 0x2707 | 0x08 | selects coil/injector channels (V8) |
| Charging-target table | 0x3A9D etc. | 0x64 base | charge-V target (id 3a reads result $360) |
| **Fan on/off temps** | — | — | **not present: fan is not PCM-controlled on this truck** |
| **Overheat limits** | — | — | no PCM overheat-fan limit; no fan output exists |

The closed-loop/O2 enable window (not fan): 0x3EA3–0x3EB4 (coolant/airflow/speed hysteresis, 0x17A70);
`$10F` bit `$40` is the "open-loop" flag it drives.

---

## Dash-usable request/decode summary (safe reads)

| purpose | inner request | reply decode | conf |
|---|---|---|---|
| any live value | `f4 <id>` | `<id> <A>` → use map/decode | confirmed |
| two-byte live value | `f4 <hi-id>` with the paired id | `<A> <id+1> <B>`, value=AB | confirmed |
| misfire count (all cyl) | `2e` | `2e <count>` | likely |
| per-cyl misfire | `2f <cyl>` | `2f <cyl> <nibble>` | likely |
| diag single value | `14 <id>` | `14 <id> <byte>` | confirmed |
| switch states | `1a 01` | `1a 01 <$110>` (run/crank,PN,brake,A/C) | confirmed |
| EEPROM mirror word | `2b` | `2b <hi> <lo>` | likely |
| set idle (if ever used) | `19 <n>` | commands n·8 rpm for 64 passes then reverts | confirmed |

Never send 24, 28, 29, 2C (RAM/EEPROM writes and the seed-key that unlocks them), nor 13/25 without the
existing engine-off / warm-idle safeties.
