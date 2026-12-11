# JTEC 56041519AE: SCI command handling (from the disassembly, 2026-12-11)

Found while mapping the diagnostic tests for Jeep Dash (jeep-dash docs/actuator-tests.md). Useful for tuning
because it shows what the stock computer will do over SCI without a reflash.

## Dispatcher
- 0x0C958: received byte in RAM $63; `cmd - 0x10` indexes the parameter-count table 0xEDD8 (0x00 none, 0x20 one,
  0x30 two, 0x38 two plus more) and the jump table 0xEDFF (commands 10-36). 0xCE96 = not supported.
- Supported: 10 codes, 11, 12, 13 actuator tests, 14 diagnostic data, 17 erase codes, 18 ASD, 19 set idle,
  1A switch test, 1B, 21 timing/sync, 22 read parameter, 23 reset memory, 24, 25 overrides, 26 read flash,
  27, 28, 29, 2A, 2B, 2C, 2D, 2E, 2F, 35. Not supported: 15, 16, 1C-20, 30-34, 36.
  (26 is the flash read Jeep Tune already uses; 27/28/29/2C/2D are candidates for memory/EEPROM access
  and security, not decoded yet.)
- RAM $D3 bit 0x10 = crank pulses seen (set at 0x2A2F2, cleared on stall timeout at 0x12CE2). 13, 17, 18 and
  part of 23 refuse or stop while it is set.

## Overrides (25 ii vv), handler 0xD5F0
vv 00 release, 01 on, 02 off; refusal answers with ~vv; timeout in RAM $35B.
- 01 purge solenoid; 04 ?; 05-0E injectors 1-10 (V8 uses 05-0C); 0F (timeout 0x1A4, clears $690),
  10, 11 (rpm window check 0xDD7C using 0x0868/0x086A), 12, 13 (gated by 0x70B3 bit 4).
- Injector-kill guard 0xDD42: coolant $A8 within [0x086D, 0x086E] (0x92..0xAE raw, C = raw - 64),
  $A6 < [0x086F] (0x02, likely vehicle speed), $80C top 5 bits clear, $DB bit 7 clear, $D6 bit 6 set.
- Injector disable flags: RAM $180 bit 0 = injector 1 (others follow in 0xD77A-0xD880).

## Actuator tests (13 mm), handler 0xCF20, mode table 0xF3E7 (0x45 entries)
Present: 01-03 and 23-24 coils; 04-06, 1D-1F, 25-26 injectors 1-8 (30, 31 = 9, 10, gated off by cal 0x2707);
07 IAC; 08 fan; 09 A/C; 0A ASD; 0B purge; 0C-10; 14-17; 1A-1C; 28-29; 2C; 2E-2F; 32-33; 3B-3D; 40-41; 43-44.
Cal byte 0x2707 bits select which coil and injector channels exist (engine configuration).

## For tuning
- The injector-kill override gives a per-cylinder contribution test without touching calibration: use it to
  confirm the cyl 1/3 suspicion before any fuel table change.
- 0x086D..0x086F and 0x0868..0x086C sit in the first 4 KB of the image, outside the calibration regions noted
  in the findings doc; they are limits for the diagnostic overrides, not engine calibration.
