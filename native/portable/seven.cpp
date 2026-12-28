// A single synchronous call owns all 7-Zip objects. Only the managed caller opens user files.
#include "Common/Common.h"
#include "Common/MyWindows.h"
#include "Common/MyInitGuid.h"
#include "Common/UTFConvert.h"
#include "Windows/PropVariant.h"
#include "7zip/IPassword.h"
#include "7zip/Common/RegisterArc.h"
#include "7zip/Archive/7z/7zHandler.h"
#include "7zip/Archive/Zip/ZipHandler.h"
#include "7zip/Archive/Wim/WimHandler.h"
#include "7zip/Compress/XzEncoder.h"
#include <vector>
#include <cstring>
#include <cstdint>

// Only statically linked input handlers are registered. No plugin or program loading.
static const CArcInfo *readers[256] = {};
void RegisterArc(const CArcInfo *info) throw() { readers[info->Id] = info; }

namespace {
using NWindows::NCOM::CPropVariant;
constexpr HRESULT passwordRequired = (HRESULT)0x80070005u;
using Callback = int64_t (*)(void *, int, int, void *, int64_t);
enum Operation { Read, Write, SeekIn, SeekOut, Resize, Item, OpenInput, OpenOutput, Progress, CloseOutput };
struct Job {
    void *state;
    Callback call;
    UString password;
    std::vector<UString> names;
    const int64_t *sizes;
    const char *zipBytes;
    unsigned zipLength;
    bool hasPassword() const { return zipLength != 0 || !password.IsEmpty(); }
    HRESULT getPassword(BSTR *p) const {
        if (!zipLength) return StringToBstr(password, p);
        // A binary BSTR preserves every encoded byte, including UTF-16/32 zeros.
        *p = SysAllocStringByteLen(zipBytes, zipLength);
        return *p ? S_OK : E_OUTOFMEMORY;
    }
    ~Job() { password.Wipe_and_Empty(); }
    int64_t io(int op, int arg = 0, void *data = nullptr, int64_t n = 0) const {
        return call(state, op, arg, data, n);
    }
};

struct Input final : IInStream, CMyUnknownImp {
    Z7_IFACES_IMP_UNK_2(ISequentialInStream, IInStream)
public:
    Job &job;
    explicit Input(Job &j): job(j) {}
};
Z7_COM7F_IMF(Input::Read(void *data, UInt32 n, UInt32 *done)) {
    auto r = job.io(::Read, 0, data, n);
    if (done) *done = r < 0 ? 0 : (UInt32)r;
    return r < 0 ? E_ABORT : S_OK;
}
Z7_COM7F_IMF(Input::Seek(Int64 offset, UInt32 origin, UInt64 *pos)) {
    auto r = job.io(SeekIn, origin, nullptr, offset);
    if (r < 0) return E_ABORT;
    if (pos) *pos = r;
    return S_OK;
}
struct Output final : IOutStream, CMyUnknownImp {
    Z7_IFACES_IMP_UNK_2(ISequentialOutStream, IOutStream)
public:
    Job &job;
    explicit Output(Job &j): job(j) {}
};
Z7_COM7F_IMF(Output::Write(const void *data, UInt32 n, UInt32 *done)) {
    auto r = job.io(::Write, 0, const_cast<void *>(data), n);
    if (done) *done = r < 0 ? 0 : (UInt32)r;
    return r < 0 ? E_ABORT : S_OK;
}
Z7_COM7F_IMF(Output::Seek(Int64 offset, UInt32 origin, UInt64 *pos)) {
    auto r = job.io(SeekOut, origin, nullptr, offset);
    if (r < 0) return E_ABORT;
    if (pos) *pos = r;
    return S_OK;
}
Z7_COM7F_IMF(Output::SetSize(UInt64 size)) {
    return job.io(Resize, 0, nullptr, size) < 0 ? E_ABORT : S_OK;
}

struct Open final : IArchiveOpenCallback, ICryptoGetTextPassword, CMyUnknownImp {
    Z7_IFACES_IMP_UNK_2(IArchiveOpenCallback, ICryptoGetTextPassword)
public:
    Job &job;
    explicit Open(Job &j): job(j) {}
};
Z7_COM7F_IMF(Open::SetTotal(const UInt64 *, const UInt64 *)) { return S_OK; }
Z7_COM7F_IMF(Open::SetCompleted(const UInt64 *, const UInt64 *)) { return job.io(Progress) < 0 ? E_ABORT : S_OK; }
Z7_COM7F_IMF(Open::CryptoGetTextPassword(BSTR *p)) {
    return job.hasPassword() ? job.getPassword(p) : passwordRequired;
}

struct Extract final : IArchiveExtractCallback, ICryptoGetTextPassword, CMyUnknownImp {
    Z7_IFACES_IMP_UNK_2(IArchiveExtractCallback, ICryptoGetTextPassword)
    Z7_IFACE_COM7_IMP(IProgress)
public:
    Job &job;
    explicit Extract(Job &j): job(j) {}
};
Z7_COM7F_IMF(Extract::SetTotal(UInt64)) { return S_OK; }
Z7_COM7F_IMF(Extract::SetCompleted(const UInt64 *)) { return job.io(Progress) < 0 ? E_ABORT : S_OK; }
Z7_COM7F_IMF(Extract::CryptoGetTextPassword(BSTR *p)) {
    return job.hasPassword() ? job.getPassword(p) : passwordRequired;
}
Z7_COM7F_IMF(Extract::GetStream(UInt32 i, ISequentialOutStream **out, Int32 mode)) {
    *out = nullptr;
    if (mode != NArchive::NExtract::NAskMode::kExtract) return S_OK;
    auto r = job.io(OpenOutput, i);
    if (r < 0) return E_ABORT;
    if (r) { *out = new Output(job); (*out)->AddRef(); }
    return S_OK;
}
Z7_COM7F_IMF(Extract::PrepareOperation(Int32)) { return S_OK; }
Z7_COM7F_IMF(Extract::SetOperationResult(Int32 result)) {
    if (result != NArchive::NExtract::NOperationResult::kOK) return E_FAIL;
    return job.io(CloseOutput) < 0 ? E_ABORT : S_OK;
}

struct Update final : IArchiveUpdateCallback, ICryptoGetTextPassword2, CMyUnknownImp {
    Z7_IFACES_IMP_UNK_2(IArchiveUpdateCallback, ICryptoGetTextPassword2)
    Z7_IFACE_COM7_IMP(IProgress)
public:
    Job &job;
    explicit Update(Job &j): job(j) {}
};
Z7_COM7F_IMF(Update::SetTotal(UInt64)) { return S_OK; }
Z7_COM7F_IMF(Update::SetCompleted(const UInt64 *)) { return job.io(Progress) < 0 ? E_ABORT : S_OK; }
Z7_COM7F_IMF(Update::CryptoGetTextPassword2(Int32 *defined, BSTR *p)) {
    *defined = job.hasPassword();
    return job.getPassword(p);
}
Z7_COM7F_IMF(Update::GetUpdateItemInfo(UInt32, Int32 *data, Int32 *props, UInt32 *old)) {
    if (data) *data = 1;
    if (props) *props = 1;
    if (old) *old = (UInt32)-1;
    return S_OK;
}
Z7_COM7F_IMF(Update::GetProperty(UInt32 i, PROPID id, PROPVARIANT *value)) {
    if (i >= job.names.size()) return E_INVALIDARG;
    CPropVariant p;
    switch (id) {
        case kpidPath: p = job.names[i]; break;
        case kpidSize: p = (UInt64)(job.sizes[i] < 0 ? 0 : job.sizes[i]); break;
        case kpidIsDir: p = job.sizes[i] < 0; break;
        case kpidIsAnti: p = false; break;
    }
    p.Detach(value);
    return S_OK;
}
Z7_COM7F_IMF(Update::GetStream(UInt32 i, ISequentialInStream **in)) {
    *in = nullptr;
    if (i >= job.names.size()) return E_INVALIDARG;
    if (job.sizes[i] < 0) return S_OK;
    if (job.io(OpenInput, i) < 0) return E_ABORT;
    *in = new Input(job);
    (*in)->AddRef();
    return S_OK;
}
Z7_COM7F_IMF(Update::SetOperationResult(Int32 result)) { return result == 0 ? S_OK : E_FAIL; }

HRESULT read(Job &j, IInArchive *archive, int limit, bool list) {
    CMyComPtr<IInStream> input = new Input(j);
    CMyComPtr<IArchiveOpenCallback> open = new Open(j);
    const UInt64 offset = 0;
    RINOK(archive->Open(input, &offset, open))
    UInt32 count;
    RINOK(archive->GetNumberOfItems(&count))
    if (count > (UInt32)limit) return E_INVALIDARG;
    std::vector<UInt32> selected;
    for (UInt32 i = 0; i < count; ++i) {
        CPropVariant path, dir, size, enc, attrib;
        RINOK(archive->GetProperty(i, kpidPath, &path))
        RINOK(archive->GetProperty(i, kpidIsDir, &dir))
        RINOK(archive->GetProperty(i, kpidSize, &size))
        RINOK(archive->GetProperty(i, kpidEncrypted, &enc))
        RINOK(archive->GetProperty(i, kpidAttrib, &attrib))
        if (size.vt == VT_UI4) size = (UInt64)size.ulVal;
        if (dir.vt == VT_BOOL && dir.boolVal && size.vt == VT_EMPTY) size = (UInt64)0;
        if (path.vt != VT_BSTR || !path.bstrVal || size.vt != VT_UI8 || size.uhVal.QuadPart > INT64_MAX) return E_FAIL;
        AString name;
        ConvertUnicodeToUTF8(path.bstrVal, name);
        int flags = (dir.vt == VT_BOOL && dir.boolVal ? 1 : 0) | (enc.vt == VT_BOOL && enc.boolVal ? 2 : 0);
        if (attrib.vt == VT_UI4 && ((attrib.ulVal & 0x400) || (attrib.ulVal >> 28) == 10)) flags |= 4;
        CPropVariant posix, link;
        RINOK(archive->GetProperty(i, kpidPosixAttrib, &posix))
        RINOK(archive->GetProperty(i, kpidSymLink, &link))
        if (link.vt == VT_BSTR || (posix.vt == VT_UI4 && (posix.ulVal & 0170000) == 0120000)) flags |= 4;
        auto r = j.io(Item, flags, (void*)name.Ptr(), size.uhVal.QuadPart);
        if (r < 0) return E_ABORT;
        if (r) selected.push_back(i);
    }
    if (list || selected.empty()) return S_OK;
    CMyComPtr<IArchiveExtractCallback> extract = new Extract(j);
    return archive->Extract(selected.data(), (UInt32)selected.size(), 0, extract);
}

UString unicode(const char *s) {
    UString value;
    if (!ConvertUTF8ToUnicode(AString(s), value)) throw E_INVALIDARG;
    return value;
}
}

// Mode 0/1/2: list, extract, create 7Z. Mode 3/4/5: ZIP. Mode 6: encode XZ. Mode 7/8/9: WIM.
extern "C"
#ifdef _WIN32
__declspec(dllexport)
#endif
int wz_seven(void *state, Callback call, int mode, const char *password, int count,
    const char *names, const int64_t *sizes, const char *method, int level, const char *solid,
    int threads, const char *encryption, int encryptNames, const char *filter,
    const char *zipBytes, unsigned zipLength) try {
    if (zipLength && (!zipBytes || mode < 3 || mode > 5)) return E_INVALIDARG;
    Job j{state, call, unicode(password), {}, sizes, zipBytes, zipLength};
    if (mode == 6) {
        auto encoder = new NCompress::NXz::CEncoder();
        CMyComPtr<ICompressCoder> coder = encoder;
        CMyComPtr<IInStream> in = new Input(j);
        CMyComPtr<IOutStream> out = new Output(j);
        RINOK(encoder->SetCoderProp(NCoderPropID::kLevel, CPropVariant((UInt32)level)))
        RINOK(encoder->SetCoderProp(NCoderPropID::kNumThreads, CPropVariant((UInt32)threads)))
        return coder->Code(in, out, nullptr, nullptr, nullptr);
    }
    // Mode 10/11: list or extract via an additional registered archive reader.
    if (mode == 10 || mode == 11) {
        for (const auto *info : readers) {
            if (!info || !info->CreateInArchive || strcmp(info->Name, method)) continue;
            CMyComPtr<IInArchive> reader = info->CreateInArchive();
            return read(j, reader, count, mode == 10);
        }
        return E_INVALIDARG;
    }
    if (mode < 0 || mode > 9) return E_INVALIDARG;
    const bool wim = mode >= 7;
    const bool zip = mode >= 3 && !wim;
    mode -= wim ? 7 : zip ? 3 : 0;
    CMyComPtr<IInArchive> archive;
    if (wim) archive = new NArchive::NWim::CHandler();
    else if (zip) archive = new NArchive::NZip::CHandler();
    else archive = new NArchive::N7z::CHandler();
    if (mode != 2) return read(j, archive, count, mode == 0);
    for (int i = 0; i < count; ++i) {
        j.names.emplace_back(unicode(names));
        names += strlen(names) + 1;
    }
    const wchar_t *keys[] = {L"0", L"x", L"mt", L"he", L"em", L"s", L"f"};
    CPropVariant values[7];
    values[0] = unicode(method);
    values[1] = (UInt32)level;
    values[2] = (UInt32)threads;
    values[3] = encryptNames && !j.password.IsEmpty();
    values[4] = unicode(encryption);
    unsigned propertyCount = 5;
    if (!zip && *solid) values[propertyCount++] = unicode(solid);
    if (!zip && *filter) {
        keys[propertyCount] = L"f";
        values[propertyCount++] = unicode(filter);
    }
    if (zip) {
        keys[0] = L"m";
        keys[3] = L"cu";
        values[3] = true;
        // A ZIP worker may otherwise request several concurrent input streams.
        values[2] = (UInt32)1;
    }
    CMyComPtr<ISetProperties> props;
    RINOK(archive.QueryInterface(IID_ISetProperties, &props))
    if (!wim) { RINOK(props->SetProperties(keys, values, propertyCount)) }
    CMyComPtr<IOutArchive> writer;
    RINOK(archive.QueryInterface(IID_IOutArchive, &writer))
    CMyComPtr<IOutStream> out = new Output(j);
    CMyComPtr<IArchiveUpdateCallback> update = new Update(j);
    return writer->UpdateItems(out, count, update);
} catch (...) { return E_FAIL; }
