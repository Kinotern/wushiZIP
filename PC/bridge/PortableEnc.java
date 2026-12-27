import com.wushizip.core.EncAdapter;
import com.wushizip.core.EncEncoder;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.Arrays;
import java.util.Base64;

/** Windows bridge to the same SSE implementation as Android. All paths are private staging files. */
public final class PortableEnc {
    public static void main(String[] args) {
        int status = 1;
        byte[] bytes = null;
        try {
            String line = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.US_ASCII)).readLine();
            bytes = Base64.getDecoder().decode(line);
            String secret = new String(bytes, StandardCharsets.UTF_8);
            if (secret.isEmpty()) throw new IOException("Missing ENC password");
            File input = new File(args[1]), output = new File(args[2]);
            if (args[0].equals("encrypt")) {
                EncEncoder.encrypt(input, output, secret, Integer.parseInt(args[3]), Integer.parseInt(args[4]), () -> false, null);
            } else if (args[0].equals("decrypt")) {
                // EncAdapter calls this only after checking the container. Let the desktop archive engine decode the ZIP.
                EncAdapter.setZipExtractor((zip, dir, stop) -> Files.move(zip.toPath(), new File(dir, "payload.zip").toPath()));
                EncAdapter.decrypt(input, output, secret, () -> false);
            } else throw new IOException("Invalid mode");
            System.out.println("SUCCESS");
            status = 0;
        } catch (Exception error) {
            System.err.println("ENC_ERROR:" + error.getClass().getSimpleName());
        } finally {
            if (bytes != null) Arrays.fill(bytes, (byte)0);
        }
        System.exit(status);
    }
}
