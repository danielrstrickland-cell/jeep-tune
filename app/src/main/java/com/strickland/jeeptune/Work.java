package com.strickland.jeeptune;

/** What the screens of the workspace share, so moving between View, Edit and Simulate keeps your place. */
final class Work {
    private Work() { }

    /** The table picked in the list (group and member), the same on View and Edit. */
    static int gi, mi;
    /** True when the Tables step was last on Edit rather than View. */
    static boolean editMode;
    /** Name of the table on screen, for the Tables step. */
    static String tableName = "";
    /** Values changed in the edit in progress; -1 until the editor has counted them. */
    static int changed = -1;
    /** The file open in View, kept so the screen can be rebuilt (theme change) without losing it. */
    static byte[] viewBytes;
    static String viewName = "";
    /** Live readings Jeep Dash sent while the editor was open (kept so any table can be filled from them). */
    static final com.strickland.jeeptune.core.LiveSamples live = new com.strickland.jeeptune.core.LiveSamples();
}
