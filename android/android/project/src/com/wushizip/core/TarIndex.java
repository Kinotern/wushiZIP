package com.wushizip.core;

import java.io.*;
import java.util.*;
import java.util.function.BooleanSupplier;
import org.apache.commons.compress.archivers.tar.TarArchiveEntry;
import org.apache.commons.compress.archivers.tar.TarArchiveInputStream;

/** Offsets are valid only for the private, immutable browse copy of an uncompressed TAR. */
final class TarIndex {
    private static final long MAX = 50L * 1024 * 1024 * 1024;
    private static void check(BooleanSupplier stop) throws InterruptedIOException {
        if (stop.getAsBoolean()) throw new InterruptedIOException("已取消");
    }
    static List<ArchiveCatalog.Entry> read(File source, BooleanSupplier stop) throws IOException {
        List<ArchiveCatalog.Entry> result = new ArrayList<>();
        long length = source.length(), modified = source.lastModified();
        try (FileInputStream file = new FileInputStream(source);
             TarArchiveInputStream tar = new TarArchiveInputStream(file, "UTF-8")) {
            TarArchiveEntry e;
            while ((e = tar.getNextTarEntry()) != null) {
                check(stop);
                if (!e.isCheckSumOK()) throw new IOException("TAR 文件头校验失败");
                if (e.isSparse() || e.isLink() || e.isSymbolicLink() || e.isCharacterDevice() || e.isBlockDevice()
                    || e.isFIFO() || !(e.isDirectory() || e.isFile())) return null; // use 7-Zip for special layouts
                String name = e.getName();
                while (name.startsWith("./")) name = name.substring(2);
                name = ArchiveCatalog.safe(name);
                if (name.isEmpty() && e.isDirectory()) continue;
                long offset = file.getChannel().position();
                if (name.isEmpty() || e.getSize() < 0 || e.getSize() > length - offset || result.size() >= 100000)
                    throw new IOException("TAR 目录或文件长度异常");
                result.add(new ArchiveCatalog.Entry(name, e.isDirectory(), e.getSize(), offset, length, modified));
            }
        }
        return result.isEmpty() ? null : result;
    }
    static void export(File source, File output, List<ArchiveCatalog.Entry> entries,
                       List<ArchiveCatalog.Entry> chosen, BooleanSupplier stop) throws IOException {
        Set<String> names = new HashSet<>();
        for (ArchiveCatalog.Entry item : chosen) names.add(item.path);
        byte[] buffer = new byte[262144];
        long total = 0;
        try (RandomAccessFile file = new RandomAccessFile(source, "r")) {
            for (ArchiveCatalog.Entry e : entries) {
                check(stop);
                String path = e.path;
                while (!names.contains(path) && path.lastIndexOf('/') >= 0) path = path.substring(0, path.lastIndexOf('/'));
                if (!names.contains(path)) continue;
                if (e.offset < 0 || file.length() != e.archiveSize || source.lastModified() != e.modified)
                    throw new IOException("TAR 已更改，请重新浏览");
                File target = new File(output, ArchiveCatalog.safe(e.path));
                File folder = e.directory ? target : target.getParentFile();
                if (!folder.isDirectory() && !folder.mkdirs()) throw new IOException("无法创建目录");
                if (e.directory) continue;
                if (e.size > MAX - total) throw new IOException("所选文件超过 50 GiB");
                total += e.size;
                if (!target.createNewFile()) throw new IOException("TAR 包含重复路径");
                file.seek(e.offset);
                try (OutputStream out = new FileOutputStream(target)) {
                    for (long left=e.size; left>0;) {
                        check(stop);
                        int n=(int)Math.min(buffer.length,left);
                        file.readFully(buffer,0,n);
                        out.write(buffer,0,n);
                        left-=n;
                    }
                }
            }
        }
    }
}
