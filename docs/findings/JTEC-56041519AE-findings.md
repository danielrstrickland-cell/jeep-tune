# JTEC 56041519AE — findings so far (as of 2026-11-25)

Flash image: 256 KB, SHA-256 `2d3c2ff48c81177c95221f3392e75f3874c808b8b00a4267842fbea24362c88b`.
Verified: read #1 and read #2 match byte for byte. The .bin is NOT in this repo (it lives in Daniel's Google Drive folder and in Jeep Tune's saved reads).

CPU: Motorola 68HC16 (CPU16), big-endian. Reset vector: PK=1, PC=0x0000 → code entry 0x10000; SP 0x87FE.
Bank 3 (0x30000–0x3FFFF) is blank 0xFF. Code ends ~0x2B3F0 ("COPYRIGHT 1994 CHRYSLER").
Part number (BCD) at 0x273F and 0x2746. Hardware code 05014152AA.

## Checksum — SOLVED (verified twice)
- 8-bit sum (carry discarded) of every byte 0x00000–0x2B3FF must equal the byte at 0x2742 (0x19 = last BCD byte of the part number). Equivalently: sum excluding 0x2742 ≡ 0x00.
- Routine 0x12B6A–0x12BD6, compare at 0x12BC8. Runs once at key-off (power-down path from 0x12994 via caller 0x12A42). Pass/fail flag in RAM 0xF8802 (bit 5 pass, bit 6 fail), reported next run via monitor 0x1B152 → fault status RAM 0x84ED. Exact DTC not confirmed.
- Fix after edits: set spare padding byte 0x2B3FF (or 0x0204) to `(old + 0x19 − sum8) & 0xFF`. Script: `tools/re/checksum.py <image> [fix_addr_hex]`.

## Formats
- 2D curve: header byte n (n = hdr & 0x7F, bit 7 = signed y), then n (x,y) byte pairs.
- 3D byte table: [rows][cols][flag] then data row-major; flag 0xFF = signed.
- 3D word table: [rows][cols][00][pad] then big-endian u16.
- RPM axis 0x2649: 17 × u16, rpm = raw/8 (608–4800). MAP prescaler curve 0x2855: kPa = raw/2.428 (14.8–105). Temps: °C = raw − 64.

## Calibration regions
0x2000–0x42AB, plus 0x045A, 0x6009, 0x6F00–0x8440, 0xA000–0xA41B.

## Tables (see def_56041519_v2.json; "?" = unconfirmed)
| What | Address | Notes |
|---|---|---|
| Main spark A (active) | 0x286B data | 17 rpm × 9 MAP, deg = raw/2. Matches drive log within median 0.2° (442 warm samples) |
| Main spark B | 0x2907 data | differs from A in ~2 cells |
| After-start spark | 0x29A3 data | was "C"; does not match warm driving (+5.2°) |
| Base fuel A / B | 0x2B92 / 0x2CC8 data | 17 × 9 u16; inj ms ≈ raw × 0.0044 (log fit). B differs from A in 29 cells (mostly 14.8 kPa) |
| Charge-temp spark retard ? | 0x2B2C (3D, signed) | IAT × MAP, 0 to −6°, only at high MAP |
| Coolant spark retard ? | 0x2AD8 (3D, signed) | down to −7° |
| Idle spark Park/Neutral ? | 0x2796 curve | vs coolant: 19° at −20 °C … 4° warm, 11–17° when hot |
| Idle spark Drive ? | 0x2783 curve | 12° to 40 °C, 19° from 60 °C |
| After-start idle spark | 0x2782 | fixed 12° |
| Idle spark add (rpm low) | 0x27AD / 0x27C0 | x = rpm error × 2 |
| Idle spark pull (rpm high) | 0x27D3 / 0x27E6 | signed |
| Idle target rpm ? | 0x3AC8 / 0x3ADB | rpm = raw × 8 (800 cold → 704 warm; B 896 hot) |
| Idle-air curve (NOT IAT spark) | 0x3E3B | driven by RAM $813 |
| Rev limit (fuel cut) | 0x3A78 u16 | raw/8 = 5300 rpm; resume −400 (0x3A76) |
| Fault-mode rev limit ? | 0x6009 | 3200 rpm |
| Speed limiter ? | 0x3A7E / 0x3A7C | ~112 mph with rpm > 2912 |
| Vehicle speed constant | 0x045A u32 | 28,800,000; mph×64 = K / VSS period; scale by GPS ratio for 31" tires |
| 3-4 upshift / downshift ? | 0xA108 / 0xA119 | x = mph×2, y = TPS counts above closed |
| TCC lockup ? | A0EB, A12A, A1B9, A27E, A3D0, A3E5 | 14-point curves |
| 1-2 / 2-3 shifts | governor-pressure code 0x22C90–0x23580, curves 0x3F59–0x3FD6 | not decoded |
| Radiator fan | — | not PCM-controlled (manual switch) |

No injector-size constant or global fuel multiplier exists; fuel changes = scale tables A and B.

## Tools
- `tools/re/dis16.py <flash.bin>` — CPU16 disassembler (port using MAME's cpu16dasm.cpp, BSD-3-Clause, in tools/re/mame/). Other scripts in tools/re are scratch helpers with hard-coded paths.
- `docs/findings/ldx_all.txt`, `scalars.txt` — table/scalar references found in code.

## Write hardware
SCI-RX = OBD pin 6 (very likely; 20 V goes here), SCI-TX = pin 7. Bootstrap: 12 V on SCI-RX key-off → key on → boot mode at 62500 baud; upload loader; 20 V on SCI-RX for flash programming. Designs in `hardware/v0.1` (full) and `hardware/v0.2` (module-based, ~$92–104). Friend suggested v0.3 with high-voltage analog switch / high-side switch / OE level-translator ICs on breakouts.
