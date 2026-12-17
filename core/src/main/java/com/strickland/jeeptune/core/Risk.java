package com.strickland.jeeptune.core;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * Flags edits that can hurt the engine: more spark (knock), less fuel (lean), a higher rev limit, a lower idle
 * target, edits that put fire in the exhaust (decel fuel cut pushed out, spark pulled on closed-throttle coast),
 * and edits to tables the def has not confirmed. The 5.9 has no knock sensor, so the computer cannot pull
 * timing back by itself. It is naturally aspirated, so there is no boost to raise. The load line between
 * "caution" and "danger" (HIGH_LOAD_KPA) is a judgement call, not a factory number.
 */
public final class Risk {
    public enum Level { NOTE, CAUTION, DANGER }

    /** At and above this manifold pressure the engine is under real load and runs open loop at wide throttle. */
    public static final double HIGH_LOAD_KPA = 60;

    /** A closed-throttle coast sits in the lowest manifold pressure columns, at and under this, above OVERRUN_RPM. */
    public static final double OVERRUN_KPA = 25;
    public static final double OVERRUN_RPM = 1400;
    /** Spark left in an overrun cell under this is a danger flag. A judgement call, not a factory number. */
    public static final double OVERRUN_MIN_DEG = 10;

    public static final class Flag {
        public final Level level;
        public final String kind, tableId, text;     // kind: knock, lean, rich, rev, idle, heat, unconfirmed, unused, speed
        Flag(Level level, String kind, String tableId, String text) {
            this.level = level;
            this.kind = kind;
            this.tableId = tableId;
            this.text = text;
        }
    }

    private Risk() { }

    private static final class Span {
        int n, hiLoad;
        double maxAbs, rLo = Double.MAX_VALUE, rHi = -Double.MAX_VALUE, cLo = Double.MAX_VALUE, cHi = -Double.MAX_VALUE, maxPct;

        void add(CalTable t, int r, int c, double delta, double baseVal) {
            n++;
            maxAbs = Math.max(maxAbs, Math.abs(delta));
            if (baseVal != 0) maxPct = Math.max(maxPct, Math.abs(delta / baseVal) * 100);
            if (!t.curve) { rLo = Math.min(rLo, t.rowAxis[r]); rHi = Math.max(rHi, t.rowAxis[r]); }
            cLo = Math.min(cLo, t.colAxis[c]);
            cHi = Math.max(cHi, t.colAxis[c]);
            if (mapCols(t) && t.colAxis[c] >= HIGH_LOAD_KPA) hiLoad++;
        }

        String where(CalTable t) {
            StringBuilder sb = new StringBuilder();
            if (!t.curve && t.rowKnown) sb.append(range(rLo, rHi, t.rowDec)).append(' ').append(t.rowUnit);
            if (t.colKnown) sb.append(sb.length() > 0 ? ", " : "").append(range(cLo, cHi, t.colDec)).append(' ').append(t.colUnit);
            return sb.length() == 0 ? "" : " (" + sb + ")";
        }
    }

    private static boolean mapCols(CalTable t) { return !t.curve && t.colKnown && "kPa".equalsIgnoreCase(t.colUnit); }

    private static String range(double a, double b, int dec) {
        String x = CellInfo.num(a, dec), y = CellInfo.num(b, dec);
        return x.equals(y) ? x : x + " to " + y;
    }

    private static String cells(int n) { return n + (n == 1 ? " cell" : " cells"); }

    public static List<Flag> analyze(CalImage cur, CalImage base) {
        List<Flag> out = new ArrayList<>();
        for (CalDef.TableDef td : cur.def.tables) {
            CalTable t = cur.table(td), b = base.table(td);
            if (!t.ok() || !b.ok() || t.rows != b.rows || t.cols != b.cols) continue;
            Span up = new Span(), down = new Span(), overrun = new Span();
            double overrunMin = Double.MAX_VALUE;
            boolean mainSpark = td.id.equals("sparkA") || td.id.equals("sparkB");
            for (int r = 0; r < t.rows; r++) for (int c = 0; c < t.cols; c++) {
                double d = t.val[r][c] - b.val[r][c];
                if (t.raw[r][c] > b.raw[r][c]) up.add(t, r, c, d, b.val[r][c]);
                else if (t.raw[r][c] < b.raw[r][c]) {
                    down.add(t, r, c, d, b.val[r][c]);
                    if (mainSpark && mapCols(t) && t.rowKnown && t.colAxis[c] <= OVERRUN_KPA && t.rowAxis[r] >= OVERRUN_RPM) {
                        overrun.add(t, r, c, d, b.val[r][c]);
                        overrunMin = Math.min(overrunMin, t.val[r][c]);
                    }
                }
            }
            if (up.n == 0 && down.n == 0) continue;
            String id = td.id, name = td.cleanName();
            if (unused(cur, td)) {
                out.add(new Flag(Level.CAUTION, "unused", id, "No effect: " + name + " is only read while EGR is commanded on, and EGR is "
                        + "switched off in this calibration. The engine runs on " + inUse(cur.def, td) + "; make the change there."));
                continue;
            }
            int dec = Math.max(t.dec, 1);
            if (id.startsWith("spark") && up.n > 0) {
                boolean hard = up.hiLoad > 0 || !mapCols(t);
                out.add(new Flag(hard ? Level.DANGER : Level.CAUTION, "knock", id, String.format(Locale.US,
                        "Knock-prone: %s raised up to %." + dec + "f %s in %s%s. %sNo knock sensor on this engine, so nothing pulls timing back. Listen for ping, 93 octane only.",
                        name, up.maxAbs, t.unit, cells(up.n), up.where(t), hard ? "" : "Light load only, lower risk. ")));
            }
            if (overrun.n > 0) {
                boolean hard = overrunMin < OVERRUN_MIN_DEG;
                out.add(new Flag(hard ? Level.DANGER : Level.CAUTION, "heat", id, String.format(Locale.US,
                        "Exhaust heat: %s pulled up to %." + dec + "f %s in %s%s, lowest now %." + dec + "f %s. On a closed-throttle coast "
                                + "late spark burns in the exhaust: hotter valves and manifolds, pops, and flame at any exhaust leak. %s",
                        name, overrun.maxAbs, t.unit, cells(overrun.n), overrun.where(t), overrunMin, t.unit,
                        hard ? "Under " + CellInfo.num(OVERRUN_MIN_DEG, 0) + " " + t.unit + " is past the mild range. Fix exhaust leaks first."
                                : "Fix exhaust leaks first and keep coasts short.")));
            }
            if (id.startsWith("spark")) {
                // knock handled above
            } else if ((id.equals("iatRetard") || id.equals("ectRetard")) && up.n > 0) {
                out.add(new Flag(Level.DANGER, "knock", id, String.format(Locale.US,
                        "Knock-prone: %s pulls up to %." + dec + "f %s less timing in %s. That removes hot-engine protection; no knock sensor on this engine.",
                        name, up.maxAbs, t.unit, cells(up.n))));
            } else if (id.startsWith("idleSpark") && up.n > 0) {
                out.add(new Flag(Level.CAUTION, "knock", id, String.format(Locale.US,
                        "%s raised up to %." + dec + "f %s in %s%s. Idle only, low knock risk, but it changes how the idle holds.",
                        name, up.maxAbs, t.unit, cells(up.n), up.where(t))));
            } else if (id.startsWith("fuel")) {
                if (down.n > 0) {
                    boolean hard = down.hiLoad > 0 || !mapCols(t);
                    out.add(new Flag(hard ? Level.DANGER : Level.CAUTION, "lean", id, String.format(Locale.US,
                            "Lean: %s lowered up to %.1f%% in %s%s. %s",
                            name, down.maxPct, cells(down.n), down.where(t),
                            hard ? "High load runs open loop, so the oxygen sensors will not correct it. Log O2 and trims before any wide-throttle pull."
                                    : "Light load only; closed loop trims should correct it. Log the fuel trims.")));
                }
                if (up.n > 0) out.add(new Flag(Level.NOTE, "rich", id, String.format(Locale.US,
                        "%s raised up to %.1f%% in %s%s. Richer; log the fuel trims.", name, up.maxPct, cells(up.n), up.where(t))));
            } else if (id.startsWith("idleRpm") && down.n > 0) {
                out.add(new Flag(Level.CAUTION, "idle", id, String.format(Locale.US,
                        "Stall risk: %s lowered up to %.0f %s in %s%s.", name, down.maxAbs, t.unit, cells(down.n), down.where(t))));
            }
            if (td.uncertain()) out.add(new Flag(Level.CAUTION, "unconfirmed", id,
                    name + " is not confirmed in the definition yet. Treat this edit as a guess until it is checked."));
        }
        for (CalDef.ScalarDef s : cur.def.scalars) {
            CalImage.Scalar now = cur.scalar(s), was = base.scalar(s);
            if (now.error != null || was.error != null || now.raw == was.raw) continue;
            String name = s.cleanName();
            if (s.id.equals("revLimit") && now.raw > was.raw) {
                out.add(new Flag(Level.CAUTION, "rev", s.id, "Rev limit raised from " + was.valueText() + " to " + now.valueText()
                        + ". Stock valve springs and the fuel table past 4800 rpm were not checked for this."));
            } else if (s.id.equals("speedK")) {
                out.add(new Flag(Level.NOTE, "speed", s.id, String.format(Locale.US,
                        "Speed constant changed %+.1f%%. Indicated speed and odometer change by the same amount, and so does anything in the computer that uses vehicle speed.",
                        (now.raw - was.raw) * 100.0 / Math.max(1, was.raw))));
            } else if (s.id.startsWith("dfcoEnter") && now.raw > was.raw) {
                out.add(new Flag(Level.CAUTION, "heat", s.id, name + " raised from " + was.valueText() + " to " + now.valueText()
                        + ". Fuel keeps flowing on a closed-throttle coast up to that rpm: pops, more exhaust heat, less engine braking, "
                        + "and flame at any exhaust leak. Fix exhaust leaks first. Set both ends the same."));
            } else if (s.id.startsWith("dfcoExit") && now.raw < was.raw) {
                out.add(new Flag(Level.CAUTION, "idle", s.id, "Stall risk: " + name + " lowered from " + was.valueText() + " to "
                        + now.valueText() + ". Fuel comes back later as the revs fall toward idle."));
            }
            if (s.uncertain()) out.add(new Flag(Level.CAUTION, "unconfirmed", s.id,
                    name + " is not confirmed in the definition yet. Treat this edit as a guess until it is checked."));
        }
        return out;
    }

    /** Flash addresses of the EGR enable thresholds (coolant and throttle); 0xFF in both means EGR can never turn on. */
    static final int EGR_MIN_COOLANT = 0x39BF, EGR_MIN_THROTTLE = 0x39BA;

    /**
     * True when the def marks a table as possibly unused and this image shows the computer never reads it. "egrOff":
     * the EGR enable thresholds are at their maximum, so the EGR-on spark and fuel tables are never selected.
     */
    public static boolean unused(CalImage img, CalDef.TableDef td) {
        if (!"egrOff".equals(td.unused) || img.data.length <= EGR_MIN_COOLANT) return false;
        return (img.data[EGR_MIN_COOLANT] & 0xFF) == 0xFF && (img.data[EGR_MIN_THROTTLE] & 0xFF) == 0xFF;
    }

    /** Name of the table that runs instead of an unused "B" table (sparkB -> sparkA, fuelB -> fuelA). */
    private static String inUse(CalDef def, CalDef.TableDef td) {
        CalDef.TableDef a = td.id.endsWith("B") ? def.table(td.id.substring(0, td.id.length() - 1) + "A") : null;
        return a == null ? "the A table" : a.cleanName();
    }

    public static Level worst(List<Flag> flags) {
        Level w = null;
        for (Flag f : flags) if (w == null || f.level.ordinal() > w.ordinal()) w = f.level;
        return w;
    }
}
