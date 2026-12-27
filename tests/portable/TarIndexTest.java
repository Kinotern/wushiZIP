import com.wushizip.core.ArchiveCatalog;
import org.apache.commons.compress.archivers.tar.*;
import java.io.*;
import java.nio.file.*;
import java.util.*;

public class TarIndexTest {
    public static void main(String[] args) throws Exception {
        File parent = Files.createTempDirectory("tar-test").toFile();
        File tar = new File(parent,"example.tar");
        String longName = "目录/" + String.join("", Collections.nCopies(45,"中文")) + ".txt";
        byte[] content = new byte[40001];
        new Random(45).nextBytes(content);
        try (TarArchiveOutputStream out = new TarArchiveOutputStream(new FileOutputStream(tar), "UTF-8")) {
            out.setLongFileMode(TarArchiveOutputStream.LONGFILE_POSIX);
            for (String name : Arrays.asList("ignore.txt",longName,"目录/empty")) {
                TarArchiveEntry e = new TarArchiveEntry(name);
                e.setSize(name.endsWith("empty") ? 0 : content.length);
                out.putArchiveEntry(e);
                if (e.getSize()>0) out.write(content);
                out.closeArchiveEntry();
            }
        }
        List<ArchiveCatalog.Entry> index=ArchiveCatalog.list("no-cli", tar,"",()->false);
        List<ArchiveCatalog.Entry> chosen=ArchiveCatalog.children(index,"","目录");
        File result=ArchiveCatalog.extract("no-cli",tar,index,chosen,"",parent,()->false);
        if (new File(result,"ignore.txt").exists() || !new File(result,"目录/empty").isFile() ||
            !Arrays.equals(content,Files.readAllBytes(new File(result,longName).toPath()))) throw new AssertionError();
        try { ArchiveCatalog.extract("no-cli",tar,index,chosen,"",parent,()->true); throw new AssertionError(); }
        catch (InterruptedIOException expected) { }
        try (OutputStream changed = new FileOutputStream(tar)) { changed.write(0); }
        try { ArchiveCatalog.extract("no-cli",tar,index,chosen,"",parent,()->false); throw new AssertionError(); }
        catch (IOException expected) { }
        if (parent.list().length != 2) throw new AssertionError("partial files");
        try (java.util.stream.Stream<Path> paths = Files.walk(parent.toPath())) {
            paths.sorted(Comparator.reverseOrder()).forEach(p -> p.toFile().delete());
        }
        System.out.println("PASS: indexed PAX TAR, Unicode, selection, empty file, stale index and cancellation");
    }
}
