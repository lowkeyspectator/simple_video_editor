// Tries the small sample films with Windows' own player before the app gets them. They repeat 24 seconds that are in the
// file only once, so every place in a film has to be the same as that place of the first round.
//
//   check.exe <film> ...        ends with 0 when all of them are fine
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mfmediaengine.h>
#include <propvarutil.h>
#include <wrl/client.h>
#include <wrl/implements.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <thread>
#include <vector>
#pragma comment(lib, "mfplat")
#pragma comment(lib, "mfreadwrite")
#pragma comment(lib, "mfuuid")
#pragma comment(lib, "mf")
#pragma comment(lib, "ole32")
#pragma comment(lib, "oleaut32")
#pragma comment(lib, "propsys")
using namespace Microsoft::WRL;

static const DWORD Video = (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, Audio = (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM;
static const int Fps = 30, Round = 24 * Fps;
static const wchar_t* name = L"";
static const char* doing = "";
static std::atomic<LONGLONG> place;

static void stop(const char* why, HRESULT h = S_OK) { printf("%ls: %s while %s, around %.3f s (0x%08lx)\n", name, why, doing, place / 1e7, (unsigned long)h); fflush(stdout); TerminateProcess(GetCurrentProcess(), 2); }
static void need(HRESULT h) { if (FAILED(h)) stop("FAILED", h); }
/// Something isn't as it should be. The first few are described.
static int wrong = 0;
template <class... T> static void odd(const char* what, T... values) { if (++wrong > 6) return; printf("%ls: ", name); printf(what, values...); printf("\n"); }

static ComPtr<IMFSourceReader> open(const wchar_t* path, DWORD stream) {
    ComPtr<IMFSourceReader> r;
    need(MFCreateSourceReaderFromURL(path, nullptr, &r));
    need(r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE));
    need(r->SetStreamSelection(stream, TRUE));
    return r;
}

/// Everything that is stored, from beginning to end and still packed. Returns how many there are.
static size_t whole(const wchar_t* path, DWORD stream, double length) {
    auto r = open(path, stream);
    std::vector<unsigned long long> first;
    size_t count = 0;
    double expected = 0;
    for (;;) {
        DWORD index, flags; LONGLONG time, lasts = 0; ComPtr<IMFSample> sample;
        need(r->ReadSample(stream, 0, &index, &flags, &time, &sample));
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) break;
        if (!sample) continue;
        place = time;
        if (std::abs(time / 1e7 - expected) > 0.001) odd("number %zu comes at %.4f s, not at %.4f s", count, time / 1e7, expected);
        need(sample->GetSampleDuration(&lasts));
        if (stream == Video) {
            ComPtr<IMFMediaBuffer> buffer; BYTE* p; DWORD size; unsigned long long sum = 14695981039346656037ull;
            need(sample->ConvertToContiguousBuffer(&buffer)); need(buffer->Lock(&p, nullptr, &size));
            // Only the end of each. Windows can put something for the decoder in front of the first one.
            for (DWORD i = size > 400 ? size - 400 : 0; i < size; i++) sum = (sum ^ p[i]) * 1099511628211ull;
            buffer->Unlock();
            if (first.size() < Round) first.push_back(sum); else if (first[count % Round] != sum) odd("picture %zu isn't the one of the first round", count);
            expected = (double)++count / Fps;
        } else { count++; expected = (time + lasts) / 1e7; }
    }
    if (std::abs(expected - length) > 0.05) odd("%s ends at %.3f s, not at %.3f s", stream == Video ? "the picture" : "the sound", expected, length);
    return count;
}

struct Look { double time = -1; std::vector<int> spots; };
static bool next(IMFSourceReader* r, Look& look) {
    for (;;) {
        DWORD index, flags; LONGLONG time; ComPtr<IMFSample> sample;
        need(r->ReadSample(Video, 0, &index, &flags, &time, &sample));
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) return false;
        if (!sample) continue;
        place = time;
        ComPtr<IMFMediaType> type; UINT32 w = 0, h = 0;
        need(r->GetCurrentMediaType(Video, &type)); need(MFGetAttributeSize(type.Get(), MF_MT_FRAME_SIZE, &w, &h));
        ComPtr<IMFMediaBuffer> buffer; ComPtr<IMF2DBuffer> flat; BYTE* p; LONG stride;
        need(sample->GetBufferByIndex(0, &buffer)); need(buffer.As(&flat)); need(flat->Lock2D(&p, &stride));
        look.time = time / 1e7;
        look.spots.clear();
        // How bright it is around 32 times 18 places.
        for (int y = 0; y < 18; y++) for (int x = 0; x < 32; x++) {
            int sum = 0, top = (int)h * (2 * y + 1) / 36 - 4, left = (int)w * (2 * x + 1) / 64 - 4;
            for (int j = 0; j < 8; j++) for (int i = 0; i < 8; i++) sum += p[(top + j) * stride + left + i];
            look.spots.push_back(sum);
        }
        flat->Unlock2D();
        return true;
    }
}

/// Jumps to places all over the film. Returns how long the slowest one took, in milliseconds.
static double jump(const wchar_t* path, double length, int times) {
    auto r = open(path, Video);
    ComPtr<IMFMediaType> type;
    need(MFCreateMediaType(&type)); need(type->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video)); need(type->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12));
    need(r->SetCurrentMediaType(Video, nullptr, type.Get()));
    std::vector<Look> first(Round);
    for (auto& look : first) if (!next(r.Get(), look)) stop("ENDS");
    const int all = (int)std::lround(length * Fps), rounds = all / Round;
    double slowest = 0;
    srand(7);
    for (int i = 0; i < times; i++) {
        // Any place, the last picture before a seam, and the first one after it. The end comes last: jumping back from there can take Windows forever.
        int n = i + 1 == times ? all - 1 : i % 4 == 1 && rounds ? (1 + rand() % rounds) * Round - 1 : i % 4 == 2 && rounds ? (1 + rand() % rounds) * Round : (int)((long long)rand() * 32768 + rand()) % (all - 60);
        n = std::clamp(n, 0, all - 1);
        ULONGLONG began = GetTickCount64();
        PROPVARIANT to; InitPropVariantFromInt64((LONGLONG)((n + 0.5) / Fps * 1e7), &to);
        need(r->SetCurrentPosition(GUID_NULL, to));
        Look look;
        while (next(r.Get(), look) && look.time < (double)n / Fps - 0.001) {}
        slowest = max(slowest, (double)(GetTickCount64() - began));
        int apart = 0; for (size_t k = 0; k < look.spots.size(); k++) apart = max(apart, std::abs(look.spots[k] - first[n % Round].spots[k]));
        if (std::abs(look.time - (double)n / Fps) > 0.001 || look.spots.empty() || apart > 64) odd("a jump to %.3f s shows the picture of %.3f s, up to %d away from the first round's", (double)n / Fps, look.time, apart / 64);
    }
    return slowest;
}

struct Notify : RuntimeClass<RuntimeClassFlags<ClassicCom>, IMFMediaEngineNotify> {
    std::atomic<bool> ready = false, jumped = false; std::atomic<unsigned long> failed = 0;
    STDMETHODIMP EventNotify(DWORD e, DWORD_PTR kind, DWORD code) override {
        if (e != MF_MEDIA_ENGINE_EVENT_TIMEUPDATE && e != MF_MEDIA_ENGINE_EVENT_PROGRESS) printf("    %ls: event %lu %llu 0x%08lx at %llu\n", name, e, (unsigned long long)kind, code, GetTickCount64());
        if (e == MF_MEDIA_ENGINE_EVENT_ERROR) failed = code ? code : (unsigned long)kind;
        if (e == MF_MEDIA_ENGINE_EVENT_CANPLAY) ready = true;
        if (e == MF_MEDIA_ENGINE_EVENT_SEEKED) jumped = true;
        return S_OK;
    }
};
/// Plays from a second before each of these times to a second after it. Returns how many pictures came up, out of 60 each.
static std::vector<int> play(const wchar_t* path, const std::vector<double>& seams) {
    ComPtr<IMFMediaEngineClassFactory> factory; ComPtr<IMFAttributes> wishes; ComPtr<IMFMediaEngine> engine; auto notify = Make<Notify>();
    need(CoCreateInstance(CLSID_MFMediaEngineClassFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory)));
    need(MFCreateAttributes(&wishes, 2)); need(wishes->SetUnknown(MF_MEDIA_ENGINE_CALLBACK, notify.Get())); need(wishes->SetUINT32(MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT, DXGI_FORMAT_B8G8R8A8_UNORM));
    need(factory->CreateInstance(MF_MEDIA_ENGINE_FORCEMUTE, wishes.Get(), &engine));
    BSTR url = SysAllocString(path); need(engine->SetSource(url)); SysFreeString(url);
    auto until = [&](auto done) { while (!done()) { if (notify->failed) stop("FAILED", (HRESULT)notify->failed.load()); Sleep(4); } };
    doing = "waiting until it can play";
    until([&] { return notify->ready.load(); });
    std::vector<int> seen;
    for (double seam : seams) {
        notify->jumped = false;
        need(engine->SetCurrentTime(seam - 1));
        doing = "jumping in the player";
        until([&] { return notify->jumped.load(); });
        doing = "playing";
        int count = 0; LONGLONG last = -1;
        need(engine->Play());
        until([&] { LONGLONG time; if (engine->OnVideoStreamTick(&time) == S_OK && time != last && time / 1e7 >= seam - 1.05) { count++; last = time; } return last / 1e7 > seam + 0.95; });
        need(engine->Pause());
        seen.push_back(count);
    }
    engine->Shutdown();
    return seen;
}

int wmain(int count, wchar_t** files) {
    setvbuf(stdout, nullptr, _IONBF, 0);
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    need(MFStartup(MF_VERSION));
    // Windows can wait forever, or go round in circles.
    std::thread([] { const char* last = ""; for (int calm = 0; calm < 100; Sleep(500)) { const char* now = doing; calm = now == last ? calm + 1 : 0; last = now; } stop("TAKES TOO LONG"); }).detach();
    int all = 0;
    for (int i = 1; i < count; i++, all += wrong, wrong = 0) {
        wchar_t path[MAX_PATH]; GetFullPathNameW(files[i], MAX_PATH, path, nullptr); name = wcsrchr(path, L'\\') + 1;
        doing = "opening it"; auto r = open(path, Video); PROPVARIANT d; PropVariantInit(&d); need(r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &d)); double length = d.uhVal.QuadPart / 1e7;
        doing = "reading all its pictures"; size_t pictures = whole(path, Video, length);
        doing = "reading all its sound"; size_t packets = whole(path, Audio, length);
        doing = "jumping"; double slowest = jump(path, length, 48);
        doing = "playing"; double half = std::floor(length / 48) * 24; auto seen = play(path, { 24, half });
        printf("%ls: %s. %d:%02d, %zu pictures and %zu packets of sound, 48 jumps of at most %.0f ms, played %d and %d of 60 pictures around %.0f s and %.0f s\n", name, wrong ? "NOT FINE" : "fine", (int)length / 60, (int)length % 60, pictures, packets, slowest, seen[0], seen[1], 24.0, half);
    }
    return all ? 1 : 0;
}
