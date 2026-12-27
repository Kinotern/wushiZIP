import java.io.*;
import java.nio.file.*;
import com.wushizip.core.PortableChecksums;

public class PortableChecksumsTest {
    static String digest(String id, byte[] data, String name, long size, File cache) throws IOException {
        return PortableChecksums.calculate(new ByteArrayInputStream(data), id, name, size, cache, () -> false);
    }
    public static void main(String[] args) throws Exception {
        byte[] data = new byte[262151];
        new java.util.Random(42).nextBytes(data);
        File cache = Files.createTempDirectory("btih").toFile();
        String name = "样例🎫.bin";
        if (PortableChecksums.ALGORITHMS.size()!=54) throw new AssertionError();
        for (String id : PortableChecksums.ALGORITHMS) {
            String result = digest(id, data, name, data.length, cache);
            if (!result.matches("[0-9A-F]+")) throw new AssertionError(id);
            if (id.equals("BTIH") && (!result.equals(digest(id,data,name,-1,cache)) ||
                result.equals(digest(id,data,"样例.bin",data.length,cache)))) throw new AssertionError(id);
        }
        if (!cache.delete()) throw new AssertionError("orphaned BTIH cache");
        try {
            PortableChecksums.calculate(new ByteArrayInputStream(data), "SHA256", name, -1, cache, () -> true);
            throw new AssertionError("ignored cancellation");
        } catch (InterruptedIOException expected) { }
        System.out.println("PASS: JNI 54 checksums, BTIH names/unknown lengths, cleanup, cancellation");
    }
}
