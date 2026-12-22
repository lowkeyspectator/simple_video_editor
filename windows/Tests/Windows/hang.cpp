// Only once: how long does Windows' reader take to open hours of video and find its sound at some moment, compared with a jump?
// open.exe <video> ...
#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <propvarutil.h>
#include <algorithm>
#include <cstdio>
#include <random>
#include <vector>
#include <wrl/client.h>
#pragma comment(lib, "mfplat")
#pragma comment(lib, "mfreadwrite")
#pragma comment(lib, "mfuuid")
#pragma comment(lib, "ole32")
#pragma comment(lib, "propsys")
using namespace Microsoft::WRL;
static const DWORD Sound = (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, All = (DWORD)MF_SOURCE_READER_ALL_STREAMS;

static double now() { LARGE_INTEGER t, f; QueryPerformanceCounter(&t); QueryPerformanceFrequency(&f); return t.QuadPart * 1000.0 / f.QuadPart; }
static ComPtr<IMFSourceReader> open(const wchar_t* file) {
    ComPtr<IMFSourceReader> r; HRESULT h = MFCreateSourceReaderFromURL(file, nullptr, &r);
    if (FAILED(h)) { printf("  can't open it: 0x%08lx\n", h); return nullptr; }
    r->SetStreamSelection(All, FALSE); r->SetStreamSelection(Sound, TRUE);
    ComPtr<IMFMediaType> t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_Float);
    if (FAILED(h = r->SetCurrentMediaType(Sound, nullptr, t.Get()))) { printf("  can't decode it: 0x%08lx\n", h); return nullptr; }
    return r;
}
// Where the first packet after a jump begins, in seconds.
static double go(IMFSourceReader* r, double to) {
    PROPVARIANT z; InitPropVariantFromInt64((LONGLONG)(to * 1e7), &z); r->SetCurrentPosition(GUID_NULL, z);
    for (;;) {
        DWORD which, flags; LONGLONG time; ComPtr<IMFSample> sample;
        if (FAILED(r->ReadSample(Sound, 0, &which, &flags, &time, &sample)) || (flags & MF_SOURCE_READERF_ENDOFSTREAM)) return -1;
        if (sample) return time / 1e7;
    }
}
static void tell(const char* what, std::vector<double> ms) { std::sort(ms.begin(), ms.end()); printf("  %-28s %6.1f ms as a rule, %6.1f to %6.1f\n", what, ms[ms.size() / 2], ms.front(), ms.back()); }

int wmain(int count, wchar_t** args) {
    if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED)) || FAILED(MFStartup(MF_VERSION))) return 1;
    std::mt19937 chance(1);
    for (int i = 1; i < count; i++) {
        printf("%ls\n", args[i]);
        double begin = now(); auto first = open(args[i]); if (!first) continue;
        go(first.Get(), 0); printf("  the very first time %.1f ms\n", now() - begin);
        PROPVARIANT d; PropVariantInit(&d); first->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &d); double length = d.uhVal.QuadPart / 1e7; printf("  lasts %.1f s\n", length);
        std::vector<double> opening, finding, jumping; double far = 0;
        for (int k = 0; k < 25; k++) {
            double to = std::uniform_real_distribution<double>(0, std::max(1.0, length - 60))(chance);
            double a = now(); auto r = open(args[i]); double b = now(); double at = go(r.Get(), to); double c = now();
            far = std::max(far, std::abs(at - to)); opening.push_back(b - a); finding.push_back(c - a);
            to = std::uniform_real_distribution<double>(0, std::max(1.0, length - 60))(chance);
            a = now(); at = go(first.Get(), to); jumping.push_back(now() - a); far = std::max(far, std::abs(at - to));
        }
        tell("opening", opening); tell("opening and finding a place", finding); tell("jumping there instead", jumping); printf("  the farthest place found was %.2f s off\n", far);
        fflush(stdout);
    }
    MFShutdown(); return 0;
}
