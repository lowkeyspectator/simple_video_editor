// Only once: how often does Windows' reader hang when it goes back from near the end of a video, and what helps?
// hang.exe <way> <seconds> <video> ...
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <propvarutil.h>
#include <atomic>
#include <cstdio>
#include <map>
#include <memory>
#include <mutex>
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
#pragma comment(lib, "propsys")
using namespace Microsoft::WRL;
static const DWORD Video = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, All = (DWORD)MF_SOURCE_READER_ALL_STREAMS;
enum { AsIs, Flushing, ToTheEnd, LowLatency, Reselecting, NeverLate, Reopening };
static int way; static std::atomic<bool> stop;
struct Worker {
    std::wstring file; unsigned seed; std::atomic<ULONGLONG> since{ 0 }; std::atomic<int> jumps{ 0 }, from{ -1 }, to{ -1 }, step{ 0 }; std::atomic<bool> ended{ false }, failed{ false }, given{ false };
};
static ComPtr<IMFSourceReader> open(const std::wstring& file) {
    ComPtr<IMFAttributes> a; MFCreateAttributes(&a, 1); if (way == LowLatency) a->SetUINT32(MF_LOW_LATENCY, TRUE);
    ComPtr<IMFSourceReader> r; if (FAILED(MFCreateSourceReaderFromURL(file.c_str(), a.Get(), &r))) return nullptr;
    r->SetStreamSelection(All, FALSE); r->SetStreamSelection(Video, TRUE);
    ComPtr<IMFMediaType> t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); t->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
    return SUCCEEDED(r->SetCurrentMediaType(Video, nullptr, t.Get())) ? r : nullptr;
}
// The time of the next picture, or -1 at the end.
static LONGLONG next(Worker& w, IMFSourceReader* r) {
    for (;;) {
        DWORD stream, flags; LONGLONG time; ComPtr<IMFSample> sample;
        w.since = GetTickCount64(); HRESULT h = r->ReadSample(Video, 0, &stream, &flags, &time, &sample); w.since = 0;
        if (FAILED(h)) { w.failed = true; return -1; }
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) { w.ended = true; return -1; }
        if (sample) return time;
    }
}
static void work(std::shared_ptr<Worker> w) {
    CoInitializeEx(nullptr, COINIT_MULTITHREADED); std::mt19937 random(w->seed);
    std::vector<LONGLONG> times;
    while (!stop && !w->given) {
        auto r = open(w->file); if (!r) { w->failed = true; return; }
        if (times.empty()) { for (LONGLONG t; (t = next(*w, r.Get())) >= 0;) times.push_back(t); r = open(w->file); }
        int n = (int)times.size(), at = 0;
        for (int i = 0; i < 60 && !stop && !w->given; i++) {
            // To near the end, and back.
            int back = 1 + random() % 40; if (way == NeverLate) back += 60;
            int k = i % 2 ? random() % (n - 60) : n - back; if (k < 0) k = 0;
            w->from = n - at; w->to = k; w->since = GetTickCount64(); w->step = 1;
            if (way == Flushing) r->Flush(Video);
            if (way == ToTheEnd && n - at < 60 && !w->ended) while (next(*w, r.Get()) >= 0) {}
            if (way == Reselecting) { r->SetStreamSelection(Video, FALSE); r->SetStreamSelection(Video, TRUE); }
            if (way == Reopening && n - at < 60) r = open(w->file);
            w->since = GetTickCount64(); w->step = 2;
            PROPVARIANT z; InitPropVariantFromInt64(times[k] + 20000, &z); w->ended = false;
            if (FAILED(r->SetCurrentPosition(GUID_NULL, z))) { w->failed = true; return; }
            w->since = 0; w->step = 3;
            for (LONGLONG t; (t = next(*w, r.Get())) >= 0 && t <= times[k] + 20000;) {}
            at = k; w->jumps++;
        }
    }
}
int wmain(int c, wchar_t** v) {
    setvbuf(stdout, nullptr, _IONBF, 0); CoInitializeEx(nullptr, COINIT_MULTITHREADED); MFStartup(MF_VERSION);
    way = _wtoi(v[1]); ULONGLONG until = GetTickCount64() + _wtoi(v[2]) * 1000ull; unsigned seed = 1; int jumps = 0, hangs = 0, failed = 0; std::map<int, int> where;
    std::vector<std::shared_ptr<Worker>> workers;
    auto start = [&](std::wstring file) { auto w = std::make_shared<Worker>(); w->file = file; w->seed = seed++; std::thread(work, w).detach(); return w; };
    for (int i = 0; i < 4; i++) workers.push_back(start(v[3 + i % (c - 3)]));
    while (GetTickCount64() < until && hangs < 60) {
        Sleep(100);
        for (auto& w : workers) {
            ULONGLONG s = w->since; bool stuck = s && GetTickCount64() - s > 5000;
            if (!stuck && !w->failed) continue;
            jumps += w->jumps; w->given = true;
            if (stuck) {
                hangs++; where[w->from]++;
                if (hangs <= 5) printf("  hangs in step %d going from %d before the end to picture %d, after %d jumps; the end was %sreached\n", w->step.load(), w->from.load(), w->to.load(), w->jumps.load(), w->ended ? "" : "not ");
                if (hangs == 1 && way == AsIs) { char b[80]; snprintf(b, sizeof b, "cmd /c stacks.cmd %lu", GetCurrentProcessId()); system(b); until += 20000; }
            } else failed++;
            w = start(w->file);
        }
    }
    stop = true; for (auto& w : workers) jumps += w->jumps;
    printf("way %d: %d jumps, %d hangs, %d failures. How many pictures before the end they began:", way, jumps, hangs, failed);
    for (auto& [k, n] : where) printf(" %d(%d)", k, n);
    printf("\n"); fflush(stdout); TerminateProcess(GetCurrentProcess(), 0); return 0;
}
