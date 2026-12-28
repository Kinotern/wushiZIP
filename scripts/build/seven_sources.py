"""Static 7-Zip ZS handlers, without console, filesystem or plugin entry points."""


def sources(c):
    cpp = c.parent / 'CPP'
    files = []
    def add(folder, names, ext='.cpp'):
        for stem in names.split():
            path = folder / (stem + ext)
            if not path.is_file(): raise FileNotFoundError(path)
            files.append(path)
    add(c, '''7zBuf2 7zCrc 7zCrcOpt 7zStream Aes AesOpt Alloc Bcj2 Bcj2Enc Bra Bra86 BraIA64 BwtSort
        Delta HuffEnc LzFind LzFindMt LzFindOpt Lzma2Dec Lzma2DecMt Lzma2Enc LzmaDec LzmaEnc MtCoder MtDec
        Ppmd7 Ppmd7Dec Ppmd7Enc Sha256 Sha256Opt Sort SwapBytes Threads Xz XzDec XzEnc XzIn XzCrc64 XzCrc64Opt''', '.c')
    for group in ('brotli', 'lz4', 'lz5', 'lizard', 'zstd', 'zstdmt', 'fast-lzma2'):
        files.extend(sorted((c / group).glob('*.c')))
    add(cpp / 'Common', '''CRC DynLimBuf IntToString LzFindPrepare MyString MyVector Sha256Prepare Sha512Prepare
        StringConvert StringToInt UTFConvert Wildcard XzCrc64Init''')
    add(cpp / 'Common', 'MyWindows')
    add(cpp / 'Windows', 'PropVariant PropVariantConv System TimeUtils Synchronization FileDir FileIO FileName FileFind')
    z = cpp / '7zip'
    add(z / 'Common', '''CreateCoder CWrappers FilterCoder InBuffer InOutTempBuffer LimitedStreams LockedStream
        MethodId MethodProps OffsetStream OutBuffer ProgressUtils PropId StreamObjects StreamUtils UniqBlocks
        MemBlocks OutMemStream ProgressMt StreamBinder VirtThread''')
    add(z / 'Archive/Common', '''CoderMixer2 DummyOutStream InStreamWithCRC ItemNameUtils MultiStream
        OutStreamWithCRC HandlerOut ParseProperties''')
    add(c, 'Ppmd8 Ppmd8Dec Ppmd8Enc Sha1 Sha1Opt', '.c')
    add(cpp / 'Common', 'Sha1Prepare')
    add(z / 'Archive/Zip', 'ZipAddCommon ZipHandler ZipHandlerOut ZipIn ZipItem ZipOut ZipUpdate')
    add(z / 'Archive/Wim', 'WimHandler WimHandlerOut WimIn')
    add(z / 'Archive/Common', 'OutStreamWithSha1 FindSignature')
    add(cpp / 'Common', 'MyXml')
    add(z / 'Compress', 'LzmsDecoder LzxDecoder XpressDecoder')
    add(z / 'Archive/Cab', 'CabBlockInStream CabHandler CabHeader CabIn CabRegister')
    add(z / 'Archive/Iso', 'IsoHandler IsoHeader IsoIn IsoRegister')
    add(z / 'Archive', 'ArHandler ArjHandler CpioHandler LzhHandler XarHandler HandlerCont RpmHandler')
    add(z / 'Archive', 'ExtHandler DmgHandler Base64Handler HfsHandler ApfsHandler SquashfsHandler')
    add(z / 'Compress', 'QuantumDecoder LzhDecoder ZlibDecoder')
    add(cpp / 'Windows', 'PropVariantUtils')
    add(z / 'Compress', 'ImplodeDecoder PpmdZip ShrinkDecoder LzfseDecoder')
    add(z / 'Crypto', 'HmacSha1 Pbkdf2HmacSha1 WzAes ZipCrypto ZipStrong')
    add(z / 'Archive/7z', '''7zCompressionMode 7zDecode 7zEncode 7zExtract 7zFolderInStream 7zHandler 7zHandlerOut
        7zHeader 7zIn 7zOut 7zProperties 7zSpecStream 7zUpdate''')
    add(z / 'Compress', '''Bcj2Coder Bcj2Register BcjCoder BcjRegister BitlDecoder BranchMisc BranchRegister ByteSwap
        BZip2Crc CopyCoder CopyRegister Deflate64Register DeltaFilter LzOutWindow FastLzma2Register XzDecoder XzEncoder''')
    for method in 'BZip2 Deflate Lzma2 Lzma Ppmd Brotli Lz4 Lz5 Lizard Zstd'.split():
        add(z / 'Compress', ' '.join(method + suffix for suffix in ['Decoder','Encoder','Register']))
    add(z / 'Crypto', '''7zAes 7zAesRegister 7zKeyDerivation Aegis256 Ascon Cascade CascadeRegister HkdfBlake2sp
        HmacSha256 HmacSha512 MyAes MyAesReg Pbkdf2HmacSha512 RandGen XChaCha20 XChaCha20Register
        XChaCha20Poly1305 XChaCha20Poly1305Register''')
    return files
