package com.wushizip.core;

import java.io.*;
import java.nio.file.Files;
import java.util.Arrays;
import java.util.Collections;
import java.nio.charset.StandardCharsets;
import java.util.zip.*;
import org.apache.commons.compress.compressors.bzip2.BZip2CompressorOutputStream;

/** Run against the Android project's compiled classes on a host JVM. */
public final class ZipRepairChecks {
    static void require(boolean condition) { if (!condition) throw new AssertionError(); }
    static int signature(byte[] bytes, int type) {
        for (int i=0; i+4<=bytes.length; i++)
            if (bytes[i]==80 && bytes[i+1]==75 && bytes[i+2]==type && bytes[i+3]==type+1) return i;
        throw new AssertionError("Missing record");
    }
    static byte[] fixture(boolean stored) throws IOException {
        ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        try (ZipOutputStream out = new ZipOutputStream(bytes)) {
            for (int i=0;i<2;i++) {
                ZipEntry entry = new ZipEntry("目录/" + i + ".bin");
                byte[] data = {(byte)i, 2, 3, 4};
                if (stored) {
                    CRC32 crc = new CRC32(); crc.update(data);
                    entry.setMethod(ZipEntry.STORED); entry.setSize(data.length); entry.setCrc(crc.getValue());
                }
                out.putNextEntry(entry); out.write(data); out.closeEntry();
            }
        }
        return bytes.toByteArray();
    }
    // Replace just the first entry, keeping the second one valid and reachable.
    static byte[] compressedFixture(int method, boolean damaged) throws IOException {
        byte[] original=fixture(true);
        int start=30+(original[26]&255), central=signature(original,1);
        byte[] packed;
        if (method==12) {
            ByteArrayOutputStream bytes=new ByteArrayOutputStream();
            try (BZip2CompressorOutputStream out=new BZip2CompressorOutputStream(bytes,1)) {
                out.write(original,start,4);
            }
            packed=bytes.toByteArray();
            if(damaged) packed[10]^=1; // block CRC; the payload still starts with BZh
        } else {
            packed=new byte[]{1,4,0,-5,-1,0,2,3,4}; // final uncompressed Deflate64 block
            if(damaged) packed[0]=7; // reserved block type
        }
        int delta=packed.length-4;
        java.nio.ByteBuffer headers=java.nio.ByteBuffer.wrap(original).order(java.nio.ByteOrder.LITTLE_ENDIAN);
        int second=central+46+Short.toUnsignedInt(headers.getShort(central+28));
        short version=(short)(method==12?46:21);
        headers.putShort(4,version).putShort(central+6,version);
        headers.putShort(8,(short)method).putShort(central+10,(short)method);
        headers.putInt(18,packed.length).putInt(central+20,packed.length);
        headers.putInt(second+42,headers.getInt(second+42)+delta);
        headers.putInt(signature(original,5)+16,central+delta);
        ByteArrayOutputStream result=new ByteArrayOutputStream();
        result.write(original,0,start); result.write(packed);
        result.write(original,start+4,original.length-start-4);
        return result.toByteArray();
    }
    static void checkAutoRecovery(File root, File input, String tool) throws Exception {
        byte[] bytes=compressedFixture(12,false);
        bytes[0]=0;
        Files.write(input.toPath(),bytes);
        ArchiveEngine engine=new ArchiveEngine(tool,Collections.emptyList(),"","",
                Collections.singletonList(StandardCharsets.UTF_8),true,s->{},()->false);
        File recovered=engine.configureBatch(Collections.singletonList(input),true,"","").extract(input,root);
        require(!engine.canDeleteOriginal() && !engine.getWarnings().isEmpty());
        require(Arrays.equals(bytes,Files.readAllBytes(input.toPath())));
        require(!new File(recovered,"目录/0.bin").exists());
        require(Arrays.equals(new byte[]{1,2,3,4},Files.readAllBytes(new File(recovered,"目录/1.bin").toPath())));
        require(Files.readString(new File(recovered,"CRC修复报告.txt").toPath()).contains("目录/0.bin"));
        System.out.println("PASS automatic recovery with damaged first ZIP header and embedded BZip2");
    }
    public static void main(String[] args) throws Exception {
        File root=Files.createTempDirectory("zip-repair-check").toFile();
        try {
            File input = new File(root, "test.zip");
            for (int test=0; test<11; test++) {
                byte[] bytes=fixture(test!=1 && test!=5);
                switch(test) {
                    case 0: case 1: bytes[signature(bytes,1)+16]^=1; break;
                    case 2: bytes[14]^=1; break;
                    case 3: bytes[30+(bytes[26]&255)]^=1; break;
                    case 4: bytes[0]=0; break;
                    case 5: bytes[signature(bytes,7)+4]^=1; break;
                    case 6: case 7: bytes=compressedFixture(12,test==7); break;
                    case 8: case 9: bytes=compressedFixture(9,test==9); break;
                    case 10: bytes=compressedFixture(12,false); bytes[30+(bytes[26]&255)]=0; break;
                }
                Files.write(input.toPath(), bytes);
                File dest = new File(root,"out"+test);
                ZipRepair.Result r=ZipRepair.rebuild(input,dest,()->false,s->{});
                boolean partial=test==3||test==4||test==7||test==9||test==10;
                require(r.saved==(partial?1:2) && r.skipped==(partial?1:0) && r.repaired==(test<6&&!partial?1:0));
                require(Arrays.equals(bytes,Files.readAllBytes(input.toPath())));
                try(ZipFile z=new ZipFile(new File(dest,partial?"仅恢复完好文件.zip":"CRC修复版.zip"))) {
                    require(z.size()==r.saved);
                    for(int i=partial?1:0; i<2; i++) {
                        ZipEntry entry=z.getEntry("目录/"+i+".bin");
                        byte[] data=z.getInputStream(entry).readAllBytes();
                        CRC32 crc=new CRC32(); crc.update(data);
                        require(crc.getValue()==entry.getCrc() && Arrays.equals(data,new byte[]{(byte)i,2,3,4}));
                    }
                }
            }
            File cancelled=new File(root,"cancelled");
            try { ZipRepair.rebuild(input,cancelled,()->true,s->{}); throw new AssertionError(); }
            catch(InterruptedIOException expected) { require(!cancelled.exists()); }
            boolean[] stop={false};
            try {
                ZipRepair.rebuild(input,cancelled,()->stop[0],s->{if(s.contains("重建"))stop[0]=true;});
                throw new AssertionError("Rebuild ignored cancellation");
            } catch(InterruptedIOException expected) { require(stop[0] && !cancelled.exists()); }
            byte[] damaged=fixture(true);
            damaged[30+(damaged[26]&255)]^=1;
            damaged[signature(damaged,1)-1]^=1;
            Files.write(input.toPath(),damaged);
            File empty=new File(root,"nothing-recovered");
            try { ZipRepair.rebuild(input,empty,()->false,s->{}); throw new AssertionError("Published an empty repair"); }
            catch(IOException expected) { require(!empty.exists() && Arrays.equals(damaged,Files.readAllBytes(input.toPath()))); }
            if(args.length>0) checkAutoRecovery(root,input,args[0]);
            System.out.println("PASS CRC repair: local, central, descriptor, payload/header, BZip2, Deflate64, cancellation");
        } finally { ArchiveEngine.remove(root); }
    }
}
