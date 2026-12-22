// Prints how Media Foundation presents a video: timestamps against the number drawn in every frame, and beep times.
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <mftransform.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <mmsystem.h>
#include <propvarutil.h>
#include <stdio.h>
#include <vector>
#include <wrl/client.h>
#pragma comment(lib,"mfplat")
#pragma comment(lib,"mfreadwrite")
#pragma comment(lib,"mfuuid")
#pragma comment(lib,"mf")
#pragma comment(lib,"d3d11")
#pragma comment(lib,"dxgi")
#pragma comment(lib,"ole32")
#pragma comment(lib,"propsys")
#pragma comment(lib,"winmm")
#pragma comment(lib,"user32")
using Microsoft::WRL::ComPtr;
static bool bad(HRESULT h, const char* what) { if (FAILED(h)) { printf("  %s failed 0x%08lx\n", what, (unsigned long)h); return true; } return false; }

static void listMfts(const GUID& cat, const GUID& sub, bool out, const char* name) {
  MFT_REGISTER_TYPE_INFO t{ MFMediaType_Video, sub }; IMFActivate** a = nullptr; UINT32 n = 0;
  HRESULT h = MFTEnumEx(cat, MFT_ENUM_FLAG_ALL, out ? nullptr : &t, out ? &t : nullptr, &a, &n);
  printf("%s: %u (0x%08lx)", name, n, (unsigned long)h);
  for (UINT32 i = 0; i < n; i++) { WCHAR* s = nullptr; UINT32 l; if (SUCCEEDED(a[i]->GetAllocatedString(MFT_FRIENDLY_NAME_Attribute, &s, &l))) { printf(" [%ls]", s); CoTaskMemFree(s); } a[i]->Release(); }
  printf("\n"); CoTaskMemFree(a);
}
static void environment() {
  printf("screen %dx%d, remote %d, wave devices %u\n", GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN), GetSystemMetrics(SM_REMOTESESSION), waveOutGetNumDevs());
  DWORD s = 0; ProcessIdToSessionId(GetCurrentProcessId(), &s); printf("session %lu, console session %lu\n", s, WTSGetActiveConsoleSessionId());
  ComPtr<IDXGIFactory1> f; if (SUCCEEDED(CreateDXGIFactory1(IID_PPV_ARGS(&f)))) { ComPtr<IDXGIAdapter1> a; for (UINT i = 0; f->EnumAdapters1(i, &a) == S_OK; i++) { DXGI_ADAPTER_DESC1 d; a->GetDesc1(&d); printf("adapter [%ls] flags %u\n", d.Description, d.Flags); a.Reset(); } }
  for (auto [t, n] : { std::pair{D3D_DRIVER_TYPE_HARDWARE,"hardware"}, std::pair{D3D_DRIVER_TYPE_WARP,"warp"} }) {
    ComPtr<ID3D11Device> d; HRESULT h = D3D11CreateDevice(nullptr, t, nullptr, D3D11_CREATE_DEVICE_VIDEO_SUPPORT | D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, &d, nullptr, nullptr);
    ComPtr<ID3D11VideoDevice> v; HRESULT q = d ? d.As(&v) : E_FAIL; printf("d3d11 %s with video 0x%08lx, video device 0x%08lx, decoder profiles %u\n", n, (unsigned long)h, (unsigned long)q, v ? v->GetVideoDecoderProfileCount() : 0);
    if (v) { ComPtr<ID3D11VideoProcessorEnumerator> e; D3D11_VIDEO_PROCESSOR_CONTENT_DESC c{ D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE,{30,1},1280,720,{30,1},1280,720,D3D11_VIDEO_USAGE_PLAYBACK_NORMAL }; printf("  video processor 0x%08lx\n", (unsigned long)v->CreateVideoProcessorEnumerator(&c, &e)); }
  }
  listMfts(MFT_CATEGORY_VIDEO_ENCODER, MFVideoFormat_H264, true, "H264 encoders"); listMfts(MFT_CATEGORY_VIDEO_ENCODER, MFVideoFormat_HEVC, true, "HEVC encoders"); listMfts(MFT_CATEGORY_VIDEO_ENCODER, MFVideoFormat_AV1, true, "AV1 encoders");
  listMfts(MFT_CATEGORY_VIDEO_DECODER, MFVideoFormat_H264, false, "H264 decoders"); listMfts(MFT_CATEGORY_VIDEO_DECODER, MFVideoFormat_HEVC, false, "HEVC decoders"); listMfts(MFT_CATEGORY_VIDEO_DECODER, MFVideoFormat_VP90, false, "VP9 decoders"); listMfts(MFT_CATEGORY_VIDEO_DECODER, MFVideoFormat_AV1, false, "AV1 decoders");
}

static int number(const BYTE* p, LONG stride, UINT w, UINT h) { int n = 0; UINT cell = w / 16; for (int i = 0; i < 16; i++) n = n * 2 + (p[(h / 8) * stride + i * cell + cell / 2] > 128); return n; }

static void compressed(const wchar_t* path) {
  ComPtr<IMFSourceReader> r; if (bad(MFCreateSourceReaderFromURL(path, nullptr, &r), "open")) return;
  PROPVARIANT d; PropVariantInit(&d); if (SUCCEEDED(r->GetPresentationAttribute((DWORD)MF_SOURCE_READER_MEDIASOURCE, MF_PD_DURATION, &d))) printf("  duration %.4f\n", d.uhVal.QuadPart / 1e7);
  for (DWORD stream : { (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, (DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM }) {
    r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE); if (FAILED(r->SetStreamSelection(stream, TRUE))) continue;
    PROPVARIANT z; InitPropVariantFromInt64(0, &z); r->SetCurrentPosition(GUID_NULL, z);
    int n = 0; LONGLONG last = 0; printf("  %s packets:", stream == (DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM ? "video" : "audio");
    for (;;) { DWORD i, fl; LONGLONG t; ComPtr<IMFSample> s; if (FAILED(r->ReadSample(stream, 0, &i, &fl, &t, &s)) || (fl & MF_SOURCE_READERF_ENDOFSTREAM)) break; if (!s) continue;
      LONGLONG du = 0, dts = 0; s->GetSampleDuration(&du); UINT32 key = 0; s->GetUINT32(MFSampleExtension_CleanPoint, &key); bool hd = SUCCEEDED(s->GetUINT64(MFSampleExtension_DecodeTimestamp, (UINT64*)&dts));
      if (n < 8) printf(" %.4f(%.4f%s%s)", t / 1e7, du / 1e7, key ? " key" : "", hd ? "" : " nodts"); n++; last = t; }
    printf(" ... n=%d last=%.4f\n", n, last / 1e7);
  }
}
static void frames(const wchar_t* path) {
  ComPtr<IMFSourceReader> r; if (bad(MFCreateSourceReaderFromURL(path, nullptr, &r), "open")) return;
  ComPtr<IMFMediaType> t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video); t->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_NV12);
  if (bad(r->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, t.Get()), "decode video")) return;
  auto run = [&](double from, int most, bool all) {
    PROPVARIANT z; InitPropVariantFromInt64((LONGLONG)(from * 1e7), &z); if (bad(r->SetCurrentPosition(GUID_NULL, z), "seek")) return;
    int n = 0, prev = -100; double pt = 0; printf("  from %.3f:", from);
    for (;;) { DWORD i, fl; LONGLONG ts; ComPtr<IMFSample> s; HRESULT h = r->ReadSample((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, &i, &fl, &ts, &s); if (bad(h, "read")) break; if (fl & MF_SOURCE_READERF_ENDOFSTREAM) break; if (!s) continue;
      ComPtr<IMFMediaType> c; r->GetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_VIDEO_STREAM, &c); UINT32 w, hh; MFGetAttributeSize(c.Get(), MF_MT_FRAME_SIZE, &w, &hh);
      ComPtr<IMFMediaBuffer> b; s->GetBufferByIndex(0, &b); ComPtr<IMF2DBuffer> b2; BYTE* p; LONG st; b.As(&b2); int v = -1; if (b2 && SUCCEEDED(b2->Lock2D(&p, &st))) { v = number(p, st, w, hh); b2->Unlock2D(); }
      double q = ts / 1e7; if (n < 4 || v != prev + 1 || q - pt > 0.05 || (n < most && !all)) printf(" %.4f=#%d", q, v); prev = v; pt = q; if (++n >= most) break; }
    printf(" ... n=%d last %.4f=#%d\n", n, pt, prev);
  };
  run(0, 100000, true); run(1.0, 5, false); run(2.51, 5, false);
}
static void sound(const wchar_t* path) {
  ComPtr<IMFSourceReader> r; if (bad(MFCreateSourceReaderFromURL(path, nullptr, &r), "open")) return;
  ComPtr<IMFMediaType> t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
  if (bad(r->SetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, nullptr, t.Get()), "decode audio")) return;
  ComPtr<IMFMediaType> c; r->GetCurrentMediaType((DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, &c); UINT32 sr = 0, ch = 0, bits = 0; c->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &sr); c->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &ch); c->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, &bits);
  r->SetStreamSelection((DWORD)MF_SOURCE_READER_ALL_STREAMS, FALSE); r->SetStreamSelection((DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, TRUE);
  LONGLONG total = 0; int quiet = 48000; double first = -1; printf("  sound %u Hz %u ch %u bit; beeps at (by timestamp / by count):", sr, ch, bits);
  for (;;) { DWORD i, fl; LONGLONG ts; ComPtr<IMFSample> s; if (FAILED(r->ReadSample((DWORD)MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, &i, &fl, &ts, &s)) || (fl & MF_SOURCE_READERF_ENDOFSTREAM)) break; if (!s) continue;
    if (first < 0) first = ts / 1e7; ComPtr<IMFMediaBuffer> b; s->ConvertToContiguousBuffer(&b); BYTE* p; DWORD l; b->Lock(&p, nullptr, &l); short* a = (short*)p; int n = l / 2 / ch;
    for (int k = 0; k < n; k++) { if (abs(a[k * ch]) > 3000) { if (quiet > 4800) printf(" %.4f/%.4f", ts / 1e7 + (double)k / sr, (double)(total + k) / sr); quiet = 0; } else quiet++; }
    total += n; b->Unlock(); }
  printf(" ... first ts %.4f, total %.4f s\n", first, (double)total / sr);
}
int wmain(int c, wchar_t** v) {
  setvbuf(stdout, nullptr, _IONBF, 0); CoInitializeEx(nullptr, COINIT_MULTITHREADED); HRESULT h = MFStartup(MF_VERSION); printf("MFStartup 0x%08lx\n", (unsigned long)h); if (FAILED(h)) return 1;
  environment();
  for (int i = 1; i < c; i++) { printf("== %ls\n", v[i]); compressed(v[i]); frames(v[i]); sound(v[i]); }
  return 0;
}
