// Only once: does Windows' reader hang with sound, HEVC, large pictures and decoders with more threads, too? How much was left to read then?
// hang.exe <way> <seconds> <number of threads, 0 for the usual, or "sound"> <farthest place before the end> <video> ...
#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <mftransform.h>
#include <codecapi.h>
#include <strmif.h>
#include <propvarutil.h>
#include <algorithm>
#include <atomic>
#include <climits>
#include <cstdio>
#include <memory>
#include <random>
#include <string>
#include <thread>
#include <vector>
#include <wrl/client.h>
#pragma comment(lib, "mfplat")
#pragma comment(lib, "mfreadwrite")
#pragma comment(lib, "mfuuid")
#pragma comment(lib, "mf")
#pragma comment(lib, "ole32")
#pragma comment(lib, "oleaut32")
#pragma comment(lib, "propsys")
using namespace Microsoft::WRL;
static const DWORD Video = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, Sound = (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, All = (DWORD)MF_SOURCE_READER_ALL_STREAMS;
enum { AsIs, Flushing, ToTheEnd, LowLatency, Reselecting, NeverLate, Reopening };
static int way, threads, reach; static DWORD stream = Video; static std::atomic<bool> stop, told;
static std::atomic<int> tried[256], hung[256];      // by how much was left to read
struct Worker {
    std::wstring file; unsigned seed; std::atomic<ULONGLONG> since{ 0 }; std::atomic<int> jumps{ 0 }, left{ -1 }, to{ -1 }, step{ 0 }; std::atomic<long> why{ 0 }; std::atomic<bool> ended{ false }, failed{ false }, given{ false };
};
static ComPtr<IMFSourceReader> open(const std::wstring& file) {
    ComPtr<IMFAttributes> a; MFCreateAttributes(&a, 1); if (way == LowLatency) a->SetUINT32(MF_LOW_LATENCY, TRUE);
    ComPtr<IMFSourceReader> r; if (FAILED(MFCreateSourceReaderFromURL(file.c_str(), a.Get(), &r))) return nullptr;
    r->SetStreamSelection(All, FALSE); r->SetStreamSelection(stream, TRUE);
    ComPtr<IMFMediaType> t; MFCreateMediaType(&t);
    t->SetGUID(MF_MT_MAJOR_TYPE, stream == Video ? MFMediaType_Video : MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE, stream == Video ? MFVideoFormat_NV12 : MFAudioFormat_Float);
    if (FAILED(r->SetCurrentMediaType(stream, nullptr, t.Get()))) return nullptr;
    ComPtr<IMFSourceReaderEx> x; ComPtr<IMFTransform> decoder; ComPtr<ICodecAPI> settings; GUID kind;
    if (stream == Video && SUCCEEDED(r.As(&x)) && SUCCEEDED(x->GetTransformForStream(stream, 0, &kind, &decoder)) && SUCCEEDED(decoder.As(&settings))) {
        const GUID number = CODECAPI_AVDecNumWorkerThreads; HRESULT h = S_FALSE; VARIANT n; VariantInit(&n);
        if (threads > 0) { n.vt = VT_UI4; n.ulVal = threads; h = settings->SetValue(&number, &n); }
        VARIANT is; VariantInit(&is); HRESULT g = settings->GetValue(&number, &is);
        if (!told.exchange(true)) printf("  threads: asked for %d (0x%08lx), has %ld (0x%08lx)\n", threads, h, is.lVal, g);
    }
    return r;
}
// The time of the next picture or packet, or -1 at the end.
static LONGLONG next(Worker& w, IMFSourceReader* r) {
    for (;;) {
        DWORD which, flags; LONGLONG time; ComPtr<IMFSample> sample;
        w.since = GetTickCount64(); HRESULT h = r->ReadSample(stream, 0, &which, &flags, &time, &sample); w.since = 0;
        if (FAILED(h)) { w.why = h; w.failed = true; return -1; }
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) { w.ended = true; return -1; }
        if (sample) return time;
    }
}
static void work(std::shared_ptr<Worker> w) {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED); std::mt19937 random(w->seed);
    std::vector<LONGLONG> times; LONGLONG end = LLONG_MAX;
    while (!stop && !w->given) {
        auto r = open(w->file); if (!r) { w->step = 0; w->failed = true; return; }
        if (times.empty()) {
            PROPVARIANT d; PropVariantInit(&d); if (SUCCEEDED(r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &d))) end = (LONGLONG)d.uhVal.QuadPart - 10000;
            for (LONGLONG t; (t = next(*w, r.Get())) >= 0;) times.push_back(t);
            r = open(w->file); if (!r) { w->failed = true; return; }
        }
        int n = (int)times.size(), left = n;
        for (int i = 0; i < 60 && !stop && !w->given; i++) {
            // To near the end, and back.
            int back = 1 + random() % reach; if (way == NeverLate) back += 100;
            int k = std::max(0, i % 2 ? (int)(random() % std::max(1, n - 100)) : n - back);
            w->left = left; w->to = k; w->since = GetTickCount64(); w->step = 1;
            if (!w->ended && left < 256) tried[left]++;
            if (way == Flushing) r->Flush(stream);
            if (way == ToTheEnd && left < 100 && !w->ended) while (next(*w, r.Get()) >= 0) {}
            if (way == Reopening && left < 100) { r = open(w->file); if (!r) { w->failed = true; return; } }
            w->since = GetTickCount64(); w->step = 2; w->ended = false;
            PROPVARIANT z; InitPropVariantFromInt64(std::max(0ll, std::min(times[k] + 20000, end)), &z);
            if (HRESULT h = r->SetCurrentPosition(GUID_NULL, z); FAILED(h)) { w->why = h; w->failed = true; return; }
            w->since = 0; w->step = 3; int read = -1;
            for (LONGLONG t; (t = next(*w, r.Get())) >= 0;) { read = (int)(std::upper_bound(times.begin(), times.end(), t + 5000) - times.begin()); if (t > times[k] + 20000) break; }
            left = w->ended ? 0 : n - read; w->jumps++;
        }
    }
}
int wmain(int c, wchar_t** v) {
    setvbuf(stdout, nullptr, _IONBF, 0); CoInitializeEx(nullptr, COINIT_MULTITHREADED); MFStartup(MF_VERSION);
    way = _wtoi(v[1]); ULONGLONG until = GetTickCount64() + _wtoi(v[2]) * 1000ull; if (!wcscmp(v[3], L"sound")) stream = Sound; threads = _wtoi(v[3]); reach = _wtoi(v[4]);
    printf("== way %d, %ls, up to %d before the end:", way, stream == Sound ? L"sound" : v[3], reach); for (int i = 5; i < c; i++) printf(" %ls", v[i]); printf("\n");
    unsigned seed = 1; int jumps = 0, hangs = 0, failed = 0;
    std::vector<std::shared_ptr<Worker>> workers;
    auto start = [&](std::wstring file) { auto w = std::make_shared<Worker>(); w->file = file; w->seed = seed++; std::thread(work, w).detach(); return w; };
    for (int i = 0; i < 4; i++) workers.push_back(start(v[5 + i % (c - 5)]));
    while (GetTickCount64() < until && hangs < 60 && failed < 200) {
        Sleep(100);
        for (auto& w : workers) {
            ULONGLONG s = w->since; bool stuck = s && GetTickCount64() - s > 5000;
            if (!stuck && !w->failed) continue;
            jumps += w->jumps; w->given = true;
            if (stuck) {
                hangs++; if (w->left >= 0 && w->left < 256) hung[w->left]++;
                if (hangs <= 3) printf("  hangs in step %d with %d left to read, going to %d, after %d jumps\n", w->step.load(), w->left.load(), w->to.load(), w->jumps.load());
                if (hangs == 1 && way == AsIs && stream == Sound) { char b[80]; snprintf(b, sizeof b, "cmd /c stacks.cmd %lu", GetCurrentProcessId()); system(b); until += 20000; }
            } else if (++failed <= 3) printf("  fails in step %d with 0x%08lx, going to %d, after %d jumps\n", w->step.load(), w->why.load(), w->to.load(), w->jumps.load());
            w = start(w->file);
        }
    }
    stop = true; for (auto& w : workers) jumps += w->jumps;
    printf("  %d jumps, %d hangs, %d failures.", jumps, hangs, failed);
    if (hangs) { printf(" Left to read:"); for (int i = 0; i < 256; i++) if (hung[i]) printf(" %d (%d of %d)", i, hung[i].load(), tried[i].load()); }
    printf("\n"); fflush(stdout); TerminateProcess(GetCurrentProcess(), 0); return 0;
}
