package com.wushizip.android;

import android.app.*;
import android.content.*;
import android.net.Uri;
import android.widget.*;
import com.wushizip.core.ChecksumService;
import com.wushizip.core.PortableChecksums;
import android.provider.OpenableColumns;
import android.database.Cursor;
import java.io.InputStream;
import java.util.*;
import java.util.concurrent.atomic.AtomicBoolean;

final class ChecksumUI {
    private ChecksumUI() {}
    static void show(Activity activity, List<Uri> sources, List<String> names) {
        if (sources == null || sources.isEmpty()) { Toast.makeText(activity, "请先添加要计算校验码的文件", Toast.LENGTH_LONG).show(); return; }
        List<Uri> selected = new ArrayList<>(sources);
        List<String> labels = new ArrayList<>(names);
        List<String> choices = new ArrayList<>();
        choices.add("常用 11 项 · 一次读取");
        choices.addAll(PortableChecksums.ALGORITHMS);
        new AlertDialog.Builder(activity).setTitle("选择校验算法")
            .setItems(choices.toArray(new String[0]), (dialog, which) ->
                run(activity, selected, labels, which == 0 ? null : choices.get(which)))
            .setNegativeButton("取消", null).show();
    }
    private static long size(Activity activity, Uri uri) {
        try (Cursor cursor = activity.getContentResolver().query(uri, new String[]{OpenableColumns.SIZE}, null, null, null)) {
            if (cursor != null && cursor.moveToFirst() && !cursor.isNull(0)) return cursor.getLong(0);
        } catch (RuntimeException ignored) { /* Some providers only offer a stream. */ }
        return -1;
    }
    private static void run(Activity activity, List<Uri> selected, List<String> labels, String algorithm) {
        AtomicBoolean cancelled = new AtomicBoolean(false);
        ProgressDialog progress = new ProgressDialog(activity);
        progress.setTitle("快速计算校验码");
        progress.setMessage("准备读取文件…");
        progress.setIndeterminate(true);
        progress.setCancelable(false);
        progress.setButton(DialogInterface.BUTTON_NEGATIVE, "取消", (dialog, which) -> cancelled.set(true));
        progress.show();
        new Thread(() -> {
            StringBuilder report = new StringBuilder();
            try {
                for (int i = 0; i < selected.size(); i++) {
                    if (cancelled.get()) throw new java.io.InterruptedIOException("已取消");
                    final int index = i;
                    activity.runOnUiThread(() -> progress.setMessage("正在读取：" + labels.get(index)));
                    LinkedHashMap<String,String> values;
                    try (InputStream input = activity.getContentResolver().openInputStream(selected.get(i))) {
                        if (algorithm == null) values = ChecksumService.calculate(input, cancelled::get, null);
                        else {
                            long length = algorithm.equals("BTIH") ? size(activity, selected.get(i)) : -1;
                            values = new LinkedHashMap<>();
                            values.put(algorithm, PortableChecksums.calculate(input, algorithm, labels.get(i), length,
                                activity.getCacheDir(), cancelled::get));
                        }
                    }
                    report.append(labels.get(i)).append((char)10);
                    for (Map.Entry<String,String> entry : values.entrySet()) report.append(entry.getKey()).append("  ").append(entry.getValue()).append((char)10);
                    report.append((char)10);
                }
                activity.runOnUiThread(() -> {
                    progress.dismiss();
                    TextView output = new TextView(activity);
                    output.setText(report.toString());
                    output.setTextIsSelectable(true);
                    output.setTextSize(13);
                    output.setPadding(32, 24, 32, 24);
                    ScrollView scroll = new ScrollView(activity); scroll.addView(output);
                    new AlertDialog.Builder(activity).setTitle("文件校验码").setView(scroll)
                        .setNeutralButton("复制全部", (dialog, which) -> activity.getSystemService(ClipboardManager.class)
                            .setPrimaryClip(ClipData.newPlainText("校验码", report.toString())))
                        .setPositiveButton("关闭", null).show();
                });
            } catch (Exception error) {
                activity.runOnUiThread(() -> {
                    progress.dismiss();
                    if (!cancelled.get()) new AlertDialog.Builder(activity).setTitle("校验码计算失败").setMessage(error.getMessage()).setPositiveButton("关闭", null).show();
                });
            }
        }, "wushiZIP-checksum").start();
    }
}
