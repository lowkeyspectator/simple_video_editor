// What Windows itself shows of the numbered test videos, as a second opinion on our own code. Prints; never fails.
// watch.exe read <video>: decodes every picture and compares the number drawn in it with its time, and jumps around.
// watch.exe play <video> ...: plays five seconds in real time with the media engine that Windows' own players use.
// watch.exe list <video>: a line for every picture with its time, its number and how bright its cells are, one for every
// tenth of a second of the sound with how loud the five notes of the test song are, and when each beep begins.
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mfmediaengine.h>
#include <mferror.h>
#include <wincodec.h>
#include <propvarutil.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <string>
#include <thread>
#include <vector>
#include <wrl/client.h>
#include <wrl/implements.h>
#pragma comment(lib, "mfplat")
#pragma comment(lib, "mfreadwrite")
#pragma comment(lib, "mfuuid")
#pragma comment(lib, "mf")
#pragma comment(lib, "ole32")
#pragma comment(lib, "oleaut32")
#pragma comment(lib, "propsys")
#pragma comment(lib, "windowscodecs")
#pragma comment(lib, "winmm")
using namespace Microsoft::WRL;

struct Seen { double time; int number; std::string cells; };
static const DWORD Video = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, Audio = (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, All = (DWORD)MF_SOURCE_READER_ALL_STREAMS;
static bool bad(HRESULT h, const char* what) { if (FAILED(h)) printf("  %s FAILED 0x%08lx\n", what, (unsigned long)h); return FAILED(h); }

static std::string runs(const std::vector<Seen>& s) {
    std::vector<std::string> parts;
    for (size_t i = 0; i < s.size();) {
        size_t j = i;
        while (j + 1 < s.size() && s[j + 1].number == s[j].number + 1) j++;
        char b[120];
        if (i == j) snprintf(b, sizeof b, "%.4f #%d", s[i].time, s[i].number); else snprintf(b, sizeof b, "%.4f-%.4f #%d-%d", s[i].time, s[j].time, s[i].number, s[j].number);
        parts.push_back(b); i = j + 1;
    }
    std::string out;
    for (size_t i = 0; i < parts.size(); i++) { if (parts.size() > 24 && i == 12) { out += "... "; i = parts.size() - 12; } out += parts[i] + ", "; }
    return out;
}
// Black or white cells across the picture, highest bit first: 16 in the top quarter, or 10 in the bottom fifth of the
// Apple app's videos.
static UINT cells = 16; static double row = 0.125;
static int number(const BYTE* p, LONG stride, UINT w, UINT h, int bytes) { int n = 0; UINT cell = w / cells; for (UINT i = 0; i < cells; i++) n = n * 2 + (p[(LONG)(h * row) * stride + (LONG)(i * cell + cell / 2) * bytes] > 128); return n; }

// How bright each cell is, as two digits. Where one clip fades into the next, they are somewhere in between.
static bool listing = false;
static std::string brightness(const BYTE* p, LONG stride, UINT w, UINT h) {
    std::string out; UINT cell = w / cells;
    for (UINT i = 0; i < cells; i++) {
        unsigned sum = 0; for (int y = -2; y <= 2; y++) for (int x = -2; x <= 2; x++) sum += p[((LONG)(h * row) + y) * stride + (LONG)(i * cell + cell / 2) + x];
        char b[4]; snprintf(b, sizeof b, "%02x", sum / 25); out += b;
    }
    return out;
}

// Windows' reader sometimes waits forever, also in videos that aren't ours. This says where, instead of holding up all the others.
static std::atomic<unsigned> reads; static char doing[100] = "opening it";
static void watchdog() {
    std::thread([] {
        unsigned last = 0;
        for (int quiet = 0; quiet < 40; Sleep(500)) { unsigned now = reads; quiet = now == last ? quiet + 1 : 0; last = now; }
        printf("  HANGS while %s\n", doing); TerminateProcess(GetCurrentProcess(), 3);
    }).detach();
}

static bool next(IMFSourceReader* r, Seen& s, double* length = nullptr) {
    for (;;) {
        DWORD stream, flags; LONGLONG time; ComPtr<IMFSample> sample;
        if (bad(r->ReadSample(Video, 0, &stream, &flags, &time, &sample), "read") || (flags & MF_SOURCE_READERF_ENDOFSTREAM)) return false;
        reads++;
        if (!sample) continue;
        ComPtr<IMFMediaType> type; r->GetCurrentMediaType(Video, &type);
        UINT32 w = 0, h = 0; MFGetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, &w, &h);
        ComPtr<IMFMediaBuffer> buffer; sample->GetBufferByIndex(0, &buffer);
        ComPtr<IMF2DBuffer> flat; BYTE* p; LONG stride; s = { time / 1e7, -1 };
        if (SUCCEEDED(buffer.As(&flat)) && SUCCEEDED(flat->Lock2D(&p, &stride))) { s.number = number(p, stride, w, h, 1); if (listing) s.cells = brightness(p, stride, w, h); flat->Unlock2D(); }
        if (length) { LONGLONG d = 0; sample->GetSampleDuration(&d); *length = d / 1e7; }
        return true;
    }
}
static std::vector<Seen> visible(const std::vector<Seen>& all) { std::vector<Seen> v; for (size_t i = 0; i < all.size(); i++) if (i + 1 == all.size() || all[i + 1].time - all[i].time > 0.0005) v.push_back(all[i]); return v; }

static bool decode(IMFSourceReader* r) {
    r->SetStreamSelection(All, FALSE); r->SetStreamSelection(Video, TRUE);
    ComPtr<IMFMediaType> t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); t->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
    return !bad(r->SetCurrentMediaType(Video, nullptr, t.Get()), "decode");
}
static void list(const wchar_t* path) {
    ComPtr<IMFSourceReader> r; if (bad(MFCreateSourceReaderFromURL(path, nullptr, &r), "open") || !decode(r.Get())) return;
    std::vector<Seen> all; Seen s; while (next(r.Get(), s)) all.push_back(s);
    for (auto& p : visible(all)) printf("P %.6f %d %s\n", p.time, p.number, p.cells.c_str());
}

static std::vector<Seen> pictures(const wchar_t* path, bool jumping) {
    ComPtr<IMFSourceReader> r; if (bad(MFCreateSourceReaderFromURL(path, nullptr, &r), "open")) return {};
    PROPVARIANT d; PropVariantInit(&d); if (SUCCEEDED(r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &d))) printf("  duration %.4f", d.uhVal.QuadPart / 1e7);
    ComPtr<IMFMediaType> native; if (SUCCEEDED(r->GetNativeMediaType(Video, 0, &native))) { UINT32 a = 0, b = 0; MFGetAttributeRatio(native.Get(), MF_MT_FRAME_RATE, &a, &b); UINT32 bits = 0; native->GetUINT32(MF_MT_AVG_BITRATE, &bits); printf(", frame rate %u/%u, %u bits/s", a, b, bits); }
    printf("\n");
    if (!decode(r.Get())) return {};
    std::vector<Seen> all; std::vector<double> lengths; Seen s; double length; reads++; snprintf(doing, sizeof doing, "reading from the start");
    while (next(r.Get(), s, &length)) { all.push_back(s); lengths.push_back(length); }
    auto seen = visible(all);
    int odd = 0; for (size_t i = 0; i + 1 < all.size(); i++) if (all[i + 1].time - all[i].time > 0.0005 && std::abs(lengths[i] - (all[i + 1].time - all[i].time)) > 0.002) odd++;
    printf("  pictures %zu, seen %zu: %s\n  pictures whose stated length is wrong: %d\n", all.size(), seen.size(), runs(seen).c_str(), odd);

    if (!jumping) return seen;
    // Jumping: read on from wherever Windows starts to the picture on screen at that time. Windows' reader sometimes waits forever when it
    // comes from close to the end and hasn't reached it, with any video. The app avoids that by opening the file anew, and so does this.
    int wrong = 0, jumps = 0; srand(5); double slowest = 0, last = 0; bool over = true;
    const double risky = seen.empty() ? 0 : seen[seen.size() - min(seen.size(), (size_t)100)].time;
    for (int i = 0; i < 25 && !seen.empty(); i++) {
        size_t k = (size_t)rand() % seen.size(); double want = seen[k].time + 0.002; snprintf(doing, sizeof doing, "going to %.4f, jump %d", want, i + 1); LARGE_INTEGER a, b, f; QueryPerformanceFrequency(&f); QueryPerformanceCounter(&a);
        if (!over && last >= risky && (bad(MFCreateSourceReaderFromURL(path, nullptr, &r), "open") || !decode(r.Get()))) break;
        PROPVARIANT z; InitPropVariantFromInt64((LONGLONG)(want * 1e7), &z); if (bad(r->SetCurrentPosition(GUID_NULL, z), "jump")) break;
        Seen now{ -1, -1 }, after{ -1, -1 }; while (!(over = !next(r.Get(), after)) && after.time <= want) now = after;
        last = after.time;
        QueryPerformanceCounter(&b); slowest = max(slowest, (double)(b.QuadPart - a.QuadPart) / f.QuadPart); jumps++;
        if (now.number != seen[k].number) { if (wrong++ < 4) printf("  jump to %.4f shows %.4f #%d, not #%d\n", want, now.time, now.number, seen[k].number); }
    }
    printf("  jumps %d, wrong %d, slowest %.0f ms\n", jumps, wrong, slowest * 1000);
    return seen;
}

// How loud each of the test song's notes is in every tenth of a second. All of them fit in there a whole number of times,
// so none of them is heard in another one's place.
static void notes(const std::vector<short>& left, UINT32 rate, double first) {
    const size_t n = rate / 10; const double turn = 6.283185307179586 / rate;
    for (size_t from = 0; from + n <= left.size(); from += n) {
        printf("M %.4f", first + (double)from / rate);
        for (int note = 440; note <= 880; note += 110) { double a = 0, b = 0; for (size_t i = 0; i < n; i++) { a += left[from + i] * cos(turn * note * i); b += left[from + i] * sin(turn * note * i); } printf(" %.1f", sqrt(a * a + b * b) * 2 / n); }
        printf("\n");
    }
}

static void sound(const wchar_t* path) {
    ComPtr<IMFSourceReader> r; if (FAILED(MFCreateSourceReaderFromURL(path, nullptr, &r))) return;
    r->SetStreamSelection(All, FALSE); if (FAILED(r->SetStreamSelection(Audio, TRUE))) { printf("  no sound\n"); return; }
    ComPtr<IMFMediaType> t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM); t->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
    if (bad(r->SetCurrentMediaType(Audio, nullptr, t.Get()), "decode sound")) return;
    ComPtr<IMFMediaType> c; r->GetCurrentMediaType(Audio, &c); UINT32 rate = 1, ch = 1; c->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &rate); c->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &ch);
    LONGLONG total = 0; int quiet = 48000, n = 0; double first = -1, worst = 0; std::string beeps; std::vector<short> left; snprintf(doing, sizeof doing, "reading the sound");
    for (;;) {
        DWORD i, flags; LONGLONG time; ComPtr<IMFSample> s;
        if (bad(r->ReadSample(Audio, 0, &i, &flags, &time, &s), "read sound") || (flags & MF_SOURCE_READERF_ENDOFSTREAM)) break;
        reads++;
        if (!s) continue;
        if (first < 0) first = time / 1e7;
        worst = max(worst, std::abs(time / 1e7 - first - (double)total / rate));
        ComPtr<IMFMediaBuffer> b; s->ConvertToContiguousBuffer(&b); BYTE* p; DWORD l; b->Lock(&p, nullptr, &l); short* a = (short*)p; int count = l / 2 / ch;
        for (int k = 0; k < count; k++) { if (abs(a[k * ch]) > 3000) { if (quiet > 4800 && n++ < 100) { char x[40]; snprintf(x, sizeof x, " %.4f", time / 1e7 + (double)k / rate); beeps += x; } quiet = 0; } else quiet++; }
        if (listing) for (int k = 0; k < count; k++) left.push_back(a[k * ch]);
        total += count; b->Unlock();
    }
    if (listing) notes(left, rate, first);
    printf("  sound %u Hz %u ch, %.4f s from %.4f, times off from the sample count by at most %.4f s, beeps at%s\n", rate, ch, (double)total / rate, first, worst, beeps.c_str());
}

struct Notify : RuntimeClass<RuntimeClassFlags<ClassicCom>, IMFMediaEngineNotify> {
    HANDLE ready = CreateEvent(nullptr, TRUE, FALSE, nullptr); std::string log; bool failed = false, ended = false;
    STDMETHODIMP EventNotify(DWORD e, DWORD_PTR p1, DWORD p2) override {
        if (e == MF_MEDIA_ENGINE_EVENT_ERROR) { char b[80]; snprintf(b, sizeof b, " error %u 0x%08lx", (unsigned)p1, (unsigned long)p2); log += b; failed = true; SetEvent(ready); }
        if (e == MF_MEDIA_ENGINE_EVENT_CANPLAY) SetEvent(ready);
        if (e == MF_MEDIA_ENGINE_EVENT_ENDED) ended = true;
        if (e == MF_MEDIA_ENGINE_EVENT_WAITING || e == MF_MEDIA_ENGINE_EVENT_BUFFERINGSTARTED || e == MF_MEDIA_ENGINE_EVENT_STALLED) log += " waiting";
        return S_OK;
    }
};
// Plays in real time without a window, and notes which picture is up at every tick.
static void play(const wchar_t* path, const std::vector<Seen>& seen, double seconds) {
    ComPtr<IMFMediaEngineClassFactory> factory; if (bad(CoCreateInstance(CLSID_MFMediaEngineClassFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory)), "engine")) return;
    auto notify = Make<Notify>(); ComPtr<IMFAttributes> a; MFCreateAttributes(&a, 2); a->SetUnknown(MF_MEDIA_ENGINE_CALLBACK, notify.Get()); a->SetUINT32(MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT, DXGI_FORMAT_B8G8R8A8_UNORM);
    ComPtr<IMFMediaEngine> engine; if (bad(factory->CreateInstance(MF_MEDIA_ENGINE_FORCEMUTE, a.Get(), &engine), "create engine")) return;
    BSTR url = SysAllocString(path); engine->SetSource(url); SysFreeString(url);
    if (WaitForSingleObject(notify->ready, 10000) != WAIT_OBJECT_0 || notify->failed) { printf("  playing FAILED:%s\n", notify->log.c_str()); engine->Shutdown(); return; }
    DWORD w = 0, h = 0; engine->GetNativeVideoSize(&w, &h);
    ComPtr<IWICImagingFactory> wic; CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&wic));
    ComPtr<IWICBitmap> bitmap; wic->CreateBitmap(w, h, GUID_WICPixelFormat32bppBGR, WICBitmapCacheOnLoad, &bitmap);
    std::vector<Seen> shown; std::vector<double> late; timeBeginPeriod(1); engine->Play();
    LARGE_INTEGER f, from, now; QueryPerformanceFrequency(&f); QueryPerformanceCounter(&from); int refused = 0; HRESULT why = S_OK;
    for (;;) {
        QueryPerformanceCounter(&now); if ((double)(now.QuadPart - from.QuadPart) / f.QuadPart > seconds + 3 || notify->ended || notify->failed || engine->GetCurrentTime() > seconds) break;
        LONGLONG time; if (engine->OnVideoStreamTick(&time) == S_OK) {
            RECT all{ 0, 0, (LONG)w, (LONG)h }; MFARGB black{ 0, 0, 0, 255 }; HRESULT t = engine->TransferVideoFrame(bitmap.Get(), nullptr, &all, &black);
            if (FAILED(t)) { refused++; why = t; } else {
                WICRect area{ 0, 0, (INT)w, (INT)h }; ComPtr<IWICBitmapLock> lock; UINT stride, size; BYTE* p; bitmap->Lock(&area, WICBitmapLockRead, &lock); lock->GetStride(&stride); lock->GetDataPointer(&size, &p);
                int n = number(p, (LONG)stride, w, h, 4); double at = engine->GetCurrentTime(); if (shown.empty() || shown.back().number != n) { shown.push_back({ time / 1e7, n }); late.push_back(at - time / 1e7); }
            }
        }
        Sleep(4);
    }
    timeEndPeriod(1);
    // Every picture that was up must be one that belongs there. Which of them were missed says how smoothly it ran.
    int wrong = 0, due = 0; std::string which; double last = shown.empty() ? 0 : shown.back().time;
    for (auto& s : shown) { bool ok = false; for (auto& e : seen) if (e.number == s.number && std::abs(e.time - s.time) < 0.002) ok = true; if (!ok) { if (wrong++ < 6) { char b[60]; snprintf(b, sizeof b, " %.4f #%d", s.time, s.number); which += b; } } }
    for (auto& e : seen) if (e.time <= last) due++;
    std::string gaps; for (size_t i = 0; i + 1 < shown.size(); i++) if (shown[i + 1].time - shown[i].time > 0.09) { char b[60]; snprintf(b, sizeof b, " %.3f->%.3f", shown[i].time, shown[i + 1].time); gaps += b; }
    printf("  played to %.2f s: %zu of %d pictures, wrong %d%s, jumps of 3 pictures or more:%s, refused %d (0x%08lx), latest %.0f ms%s\n", last, shown.size(), due, wrong, which.c_str(), gaps.empty() ? " none" : gaps.c_str(), refused, (unsigned long)why, late.empty() ? 0 : *std::max_element(late.begin(), late.end()) * 1000, notify->log.c_str());
    engine->Shutdown();
}

int wmain(int c, wchar_t** v) {
    setvbuf(stdout, nullptr, _IONBF, 0); CoInitializeEx(nullptr, COINIT_MULTITHREADED); if (c < 3 || bad(MFStartup(MF_VERSION), "MFStartup")) return 1;
    if (wcscmp(v[1], L"list") == 0) { listing = true; setvbuf(stdout, nullptr, _IOFBF, 1 << 16); list(v[2]); sound(v[2]); return 0; }
    bool playing = wcscmp(v[1], L"play") == 0; if (!playing) watchdog();
    for (int i = 2; i < c; i++) {
        wchar_t full[MAX_PATH]; GetFullPathNameW(v[i], MAX_PATH, full, nullptr); const wchar_t* name = wcsrchr(full, L'\\') + 1;
        bool apple = wcsncmp(name, L"apple", 5) == 0; cells = apple ? 10 : 16; row = apple ? 0.9 : 0.125;
        printf("== %ls\n", name); auto seen = pictures(full, !playing);
        if (!playing) sound(full); else if (!seen.empty()) play(full, seen, 5);
    }
    return 0;
}
