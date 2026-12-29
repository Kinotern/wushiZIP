package com.wushizip.core;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.StandardOpenOption;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.function.BooleanSupplier;
import java.util.function.Consumer;
import java.util.zip.ZipEntry;
import java.util.zip.ZipOutputStream;

/** Rebuild a separate archive from verified files; never rewrite the source CRC to match bad data. */
public final class ZipRepair {
    private ZipRepair() {}

    public static final class Result {
        final Map<File,Long> verified = new LinkedHashMap<>();
        private final StringBuilder details = new StringBuilder();
        int saved, skipped, repaired;
        void skip(String name, String reason) {
            skipped++;
            details.append("跳过：").append(name).append(" · ").append(reason).append('\n');
        }
        void fixed(String name) {
            repaired++;
            details.append("CRC 记录不一致，已按另一份记录核实：").append(name).append('\n');
        }
        public String summary() {
            return "通过校验 " + saved + " 个文件，跳过 " + skipped + " 项"
                    + (repaired == 0 ? "" : "，其中 " + repaired + " 个文件按备用 CRC 核实");
        }
        void report(File folder) throws IOException {
            String message = summary() + "。原包已保留。\n" + details
                    + (skipped == 0 ? "" : "未通过校验的内容未导出，请从备份恢复或重新下载。\n");
            Files.write(Restorers.unique(folder, "CRC修复报告.txt").toPath(), message.getBytes(StandardCharsets.UTF_8), StandardOpenOption.CREATE_NEW);
        }
    }

    public static Result rebuild(File input, File output, BooleanSupplier stop, Consumer<String> log) throws IOException {
        if (!output.mkdir()) throw new IOException("无法创建新的修复目录。");
        File files = new File(output, "verified").getCanonicalFile();
        boolean complete = false;
        try {
            Result result = ZipDecoder.recover(input, files, stop, log);
            File archive = new File(output, result.skipped == 0 ? "CRC修复版.zip" : "仅恢复完好文件.zip");
            log.accept("正在重建 ZIP…");
            byte[] buffer = new byte[128 * 1024];
            try (ZipOutputStream zip = new ZipOutputStream(new BufferedOutputStream(
                    Files.newOutputStream(archive.toPath(), StandardOpenOption.CREATE_NEW)))) {
                for (Map.Entry<File,Long> item : result.verified.entrySet()) {
                    if (stop.getAsBoolean()) throw new InterruptedIOException("已取消");
                    File file = item.getKey();
                    boolean folder = file.isDirectory();
                    String path = files.toPath().relativize(file.toPath()).toString().replace(File.separatorChar, '/');
                    ZipEntry entry = new ZipEntry(folder ? path + "/" : path);
                    entry.setMethod(ZipEntry.STORED);
                    entry.setSize(folder ? 0 : file.length());
                    entry.setCrc(item.getValue());
                    zip.putNextEntry(entry);
                    if (!folder) try (InputStream in = new FileInputStream(file)) {
                        int n;
                        while ((n = in.read(buffer)) != -1) {
                            if (stop.getAsBoolean()) throw new InterruptedIOException("已取消");
                            zip.write(buffer, 0, n);
                        }
                    }
                    zip.closeEntry();
                    if (!folder) Files.delete(file.toPath());
                }
            }
            ArchiveEngine.remove(files);
            if (files.exists()) throw new IOException("无法清理修复临时目录。");
            result.report(output);
            if (stop.getAsBoolean()) throw new InterruptedIOException("已取消");
            complete = true;
            return result;
        } finally { if (!complete) ArchiveEngine.remove(output); }
    }
}
