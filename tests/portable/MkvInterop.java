import com.wushizip.core.MediaContainers;
import com.wushizip.core.Restorers;
import java.io.File;
import java.nio.file.Files;

class MkvInterop {
    public static void main(String[] args) throws Exception {
        File temp = new File(args[0]);
        var files = Restorers.mkvAttachments(new File(args[1]), temp, () -> false);
        if (files.size() != 1 || Files.mismatch(files.get(0).toPath(), new File(args[2]).toPath()) != -1)
            throw new AssertionError("MKV attachment differs from mkvextract output");
        MediaContainers.mkv(new File(args[3]), new File(temp, "android.mkv"), new File(args[4]), () -> false);
    }
}
