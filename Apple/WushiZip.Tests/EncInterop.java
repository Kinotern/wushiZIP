import com.wushizip.core.EncAdapter;
import com.wushizip.core.EncEncoder;
import java.nio.file.*;
import java.util.zip.*;

/** Fixture generator and reader using the shipped Android implementation. */
public class EncInterop {
    public static void main(String[] args) throws Exception {
        Path root = Paths.get(args[0]);
        String password = "测试テスト42";
        Path zip = root.resolve("input.zip");
        Files.createDirectories(root);
        if (args[1].equals("write")) {
            byte[] data = new byte[270013];
            new java.util.Random(42).nextBytes(data);
            Files.write(root.resolve("sample.bin"), data);
            try (ZipOutputStream out = new ZipOutputStream(Files.newOutputStream(zip))) {
                out.putNextEntry(new ZipEntry("sample.bin"));
                out.write(data);
                out.closeEntry();
            }
        }
        for (int version = 3; version <= 4; version++) for (int code = 0; code < 8; code++) {
            String suffix = version + "-" + code;
            if (args[1].equals("write")) {
                EncEncoder.encrypt(zip.toFile(), root.resolve("android-" + suffix + ".enc").toFile(), password, version, code, () -> false, null);
            } else {
                Path target = root.resolve("decoded-" + suffix);
                EncAdapter.decrypt(root.resolve("apple-" + suffix + ".enc").toFile(), target.toFile(), password, () -> false);
                if (Files.mismatch(root.resolve("sample.bin"), target.resolve("sample.bin")) != -1) throw new AssertionError(suffix);
            }
            System.out.println("PASS " + args[1] + " " + suffix);
        }
    }
}
