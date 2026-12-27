package com.wushizip.core;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.function.BooleanSupplier;

/** Single algorithm mode. The caller owns the input stream. */
public final class PortableChecksums {
    private static native void init();
    private static native String name(int index);
    private static native long open(int index, byte[] filename, long length);
    private static native int update(long context, byte[] data, int size);
    private static native String finish(long context);
    private static native void close(long context);
    public static final List<String> ALGORITHMS;
    static {
        System.loadLibrary("wzportable");
        init();
        ArrayList<String> ids = new ArrayList<>();
        String id;
        while ((id = name(ids.size())) != null) ids.add(id);
        ALGORITHMS = Collections.unmodifiableList(ids);
    }
    private PortableChecksums() {}
    private static void check(BooleanSupplier stop) throws InterruptedIOException {
        if (Thread.currentThread().isInterrupted() || stop.getAsBoolean()) throw new InterruptedIOException("校验已取消");
    }
    public static String calculate(InputStream input, String algorithm, String filename, long length,
                                   File cache, BooleanSupplier stop) throws IOException {
        check(stop);
        if (input == null) throw new IOException("无法打开所选文件");
        int index = ALGORITHMS.indexOf(algorithm);
        if (index < 0) throw new IOException("不支持的校验算法：" + algorithm);
        boolean btih = algorithm.equals("BTIH");
        byte[] buffer = new byte[262144];
        if (btih && length < 0) {
            File copy = File.createTempFile("wz-btih-", ".tmp", cache);
            try {
                try (OutputStream out = new FileOutputStream(copy)) {
                    int count;
                    while ((count = input.read(buffer)) != -1) { check(stop); out.write(buffer, 0, count); }
                }
                try (InputStream in = new FileInputStream(copy)) {
                    return calculate(in, algorithm, filename, copy.length(), cache, stop);
                }
            } finally { copy.delete(); }
        }
        long handle = open(index, filename.getBytes(StandardCharsets.UTF_8), length);
        if (handle == 0) throw new IOException("无法初始化校验算法：" + algorithm);
        try {
            long total = 0;
            int count;
            while ((count = input.read(buffer)) != -1) {
                check(stop);
                if (update(handle, buffer, count) != 0) throw new IOException("计算校验码失败");
                total += count;
            }
            check(stop);
            if (btih && total != length) throw new IOException("读取期间文件大小发生变化，请重试");
            String value = finish(handle);
            if (value == null) throw new IOException("校验结果为空");
            return value;
        } finally { close(handle); }
    }
}
