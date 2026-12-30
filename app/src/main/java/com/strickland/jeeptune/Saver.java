package com.strickland.jeeptune;

import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.net.Uri;
import android.os.Build;
import android.provider.MediaStore;

import android.content.Intent;

import com.strickland.jeeptune.core.ExportText;
import com.strickland.jeeptune.core.JobStore;
import com.strickland.jeeptune.core.ReadJob;
import com.strickland.jeeptune.core.Summary;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;

/** Copies a job's files to Downloads/JeepTune/ through MediaStore. */
final class Saver {
    private Saver() { }

    static String save(Context c, ReadJob job, JobStore store) throws IOException {
        if (Build.VERSION.SDK_INT < 29) throw new IOException("Saving to Downloads needs Android 10 or newer");
        job.flush();
        Files.write(new File(job.dir, "summary.txt").toPath(), Summary.build(job, store).getBytes(StandardCharsets.UTF_8));
        copy(c, new File(job.dir, "flash.bin"), "jeeptune-" + job.id + ".bin", "application/octet-stream");
        copy(c, new File(job.dir, "log.txt"), "jeeptune-" + job.id + "-log.txt", "text/plain");
        copy(c, new File(job.dir, "progress.json"), "jeeptune-" + job.id + "-progress.json", "application/json");
        copy(c, new File(job.dir, "summary.txt"), "jeeptune-" + job.id + "-summary.txt", "text/plain");
        return "Saved to Downloads/JeepTune/jeeptune-" + job.id + ".bin";
    }

    /** Opens the share sheet with summary.txt, flash.bin and log.txt. */
    static Intent shareIntent(ReadJob job) {
        return shareIntent(job, "Send to Google Drive or another app", "summary.txt", "flash.bin", "log.txt");
    }

    private static Intent shareIntent(ReadJob job, String title, String... names) {
        JobFileProvider.root = job.dir.getParentFile();
        ArrayList<Uri> uris = new ArrayList<>();
        for (String n : names) {
            if (new File(job.dir, n).exists()) uris.add(Uri.parse("content://" + JobFileProvider.AUTHORITY + "/" + job.id + "/" + n));
        }
        Intent i = new Intent(Intent.ACTION_SEND_MULTIPLE);
        i.setType("*/*");
        i.putParcelableArrayListExtra(Intent.EXTRA_STREAM, uris);
        i.putExtra(Intent.EXTRA_SUBJECT, "Jeep Tune " + job.id);
        i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
        android.content.ClipData cd = android.content.ClipData.newRawUri("files", uris.get(0));
        for (int k = 1; k < uris.size(); k++) cd.addItem(new android.content.ClipData.Item(uris.get(k)));
        i.setClipData(cd);
        return Intent.createChooser(i, title).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
    }

    /** Share sheet with the verified flash.bin plus a .sha256 text file (hash, file name, part number). No upload happens here. */
    static Intent exportIntent(ReadJob job) throws IOException {
        if (job.verifiedOf.isEmpty()) throw new IOException("not a verified copy");
        job.flush();
        String binName = "jeeptune-" + job.id + "-flash.bin";
        String text = ExportText.sha256File(Summary.sha256(new File(job.dir, "flash.bin")), binName, "", job.id, "matches " + job.verifiedOf);
        Files.write(new File(job.dir, "flash.sha256").toPath(), text.getBytes(StandardCharsets.UTF_8));
        return shareIntent(job, "Export verified copy", "flash.bin", "flash.sha256");
    }

    /** Writes one file made in the app into Downloads/JeepTune/ and returns the name it got. */
    static String saveBytes(Context c, byte[] data, String name) throws IOException {
        if (Build.VERSION.SDK_INT < 29) throw new IOException("Saving to Downloads needs Android 10 or newer");
        File tmp = new File(c.getCacheDir(), name);
        Files.write(tmp.toPath(), data);
        copy(c, tmp, name, "application/octet-stream");
        tmp.delete();
        return "Saved to Downloads/JeepTune/" + name;
    }

    private static void copy(Context c, File src, String name, String mime) throws IOException {
        if (!src.exists()) {
            if (name.endsWith("-log.txt")) return;
            throw new IOException("missing " + src.getName());
        }
        ContentResolver r = c.getContentResolver();
        ContentValues v = new ContentValues();
        v.put(MediaStore.MediaColumns.DISPLAY_NAME, name);
        v.put(MediaStore.MediaColumns.MIME_TYPE, mime);
        v.put(MediaStore.MediaColumns.RELATIVE_PATH, "Download/JeepTune");
        v.put(MediaStore.MediaColumns.IS_PENDING, 1);
        Uri u = r.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
        if (u == null) throw new IOException("could not create " + name);
        try (InputStream in = new FileInputStream(src); OutputStream out = r.openOutputStream(u)) {
            if (out == null) throw new IOException("could not open " + name);
            byte[] buf = new byte[65536];
            int n;
            while ((n = in.read(buf)) > 0) out.write(buf, 0, n);
        }
        v.clear();
        v.put(MediaStore.MediaColumns.IS_PENDING, 0);
        r.update(u, v, null, null);
    }
}
