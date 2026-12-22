// Only once: how long does a jump take in hours of video, depending on where it goes? And does Windows read much of the file for it?
// far.exe <video> ...
#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <propvarutil.h>
#include <algorithm>
#include <cstdio>
#include <vector>
#include <wrl/client.h>
#pragma comment(lib, "mfplat")
#pragma comment(lib, "mfreadwrite")
#pragma comment(lib, "mfuuid")
#pragma comment(lib, "ole32")
#pragma comment(lib, "propsys")
using namespace Microsoft::WRL;
static const DWORD Video = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, Sound = (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, All = (DWORD)MF_SOURCE_READER_ALL_STREAMS;

static double now() { LARGE_INTEGER t, f; QueryPerformanceCounter(&t); QueryPerformanceFrequency(&f); return t.QuadPart * 1000.0 / f.QuadPart; }
static double used() { FILETIME a, b, kernel, user; GetProcessTimes(GetCurrentProcess(), &a, &b, &kernel, &user); return (((ULONGLONG)kernel.dwHighDateTime << 32 | kernel.dwLowDateTime) + ((ULONGLONG)user.dwHighDateTime << 32 | user.dwLowDateTime)) / 1e4; }
static double megabytes() { IO_COUNTERS io{}; GetProcessIoCounters(GetCurrentProcess(), &io); return io.ReadTransferCount / 1e6; }
static ComPtr<IMFSourceReader> open(const wchar_t* file, DWORD stream, bool decoding) {
    ComPtr<IMFSourceReader> r; HRESULT h = MFCreateSourceReaderFromURL(file, nullptr, &r);
    if (FAILED(h)) { printf("  can't open it: 0x%08lx\n", h); return nullptr; }
    r->SetStreamSelection(All, FALSE); r->SetStreamSelection(stream, TRUE);
    if (!decoding) return r;
    ComPtr<IMFMediaType> t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE, stream == Video ? MFMediaType_Video : MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE, stream == Video ? MFVideoFormat_NV12 : MFAudioFormat_Float);
    if (FAILED(h = r->SetCurrentMediaType(stream, nullptr, t.Get()))) { printf("  can't decode it: 0x%08lx\n", h); return nullptr; }
    return r;
}
// Where the first picture or packet after a jump is, in seconds.
static double go(IMFSourceReader* r, DWORD stream, double to) {
    PROPVARIANT z; InitPropVariantFromInt64((LONGLONG)(to * 1e7), &z); r->SetCurrentPosition(GUID_NULL, z);
    for (;;) {
        DWORD which, flags; LONGLONG time; ComPtr<IMFSample> sample;
        if (FAILED(r->ReadSample(stream, 0, &which, &flags, &time, &sample)) || (flags & MF_SOURCE_READERF_ENDOFSTREAM)) return -1;
        if (sample) return time / 1e7;
    }
}

int wmain(int count, wchar_t** args) {
    if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED)) || FAILED(MFStartup(MF_VERSION))) return 1;
    for (int i = 1; i < count; i++)
        for (int kind : { 1, 2, 0 }) {
            DWORD stream = kind == 0 ? Video : Sound;
            double begin = now(); auto r = open(args[i], stream, kind < 2); double opened = now() - begin; if (!r) continue;
            printf("%ls, %s\n", args[i], kind == 0 ? "pictures" : kind == 1 ? "sound" : "sound without decoding it"); printf("  opening it took %.1f ms\n", opened);
            PROPVARIANT d; PropVariantInit(&d); r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &d); double length = d.uhVal.QuadPart / 1e7;
            for (double minute : { 0.5, 5.0, 15.0, 30.0, 60.0, 90.0, 120.0, 179.0 }) {
                double to = minute * 60 + 1.3; if (to > length - 5) break;
                std::vector<double> ms; double work = 0, read = 0, at = 0; const int times = 5;
                for (int k = 0; k < times; k++) {
                    go(r.Get(), stream, 7);     // from elsewhere each time
                    double a = now(), u = used(), m = megabytes(); at = go(r.Get(), stream, to + k * 0.1); ms.push_back(now() - a); work += used() - u; read += megabytes() - m;
                }
                std::sort(ms.begin(), ms.end());
                printf("  to minute %5.1f: %7.1f ms (%6.1f to %6.1f), %6.1f ms of work, %7.2f MB read, lands at %.2f\n", minute, ms[times / 2], ms.front(), ms.back(), work / times, read / times, at);
            }
            fflush(stdout);
        }
    MFShutdown(); return 0;
}
