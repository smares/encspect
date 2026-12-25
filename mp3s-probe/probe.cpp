// Black-box probe: which channel counts does Windows' own MP3 decoder offer for an MP3 Surround file, and what does it write?
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mftransform.h>
#include <mferror.h>
#include <propvarutil.h>
#include <cstdio>
#include <cmath>
#include <vector>
#include <string>
#pragma comment(lib,"mfplat.lib")
#pragma comment(lib,"mfreadwrite.lib")
#pragma comment(lib,"mfuuid.lib")
#pragma comment(lib,"mf.lib")
#pragma comment(lib,"ole32.lib")
static std::string sub(const GUID& g){ if(g==MFAudioFormat_PCM)return "PCM"; if(g==MFAudioFormat_Float)return "Float"; if(g==MFAudioFormat_MP3)return "MP3"; char b[40]; sprintf_s(b,"%08lx",g.Data1); return b; }
static void show(const char* w,IMFMediaType* t){ GUID g{}; UINT32 c=0,r=0,b=0,m=0; t->GetGUID(MF_MT_SUBTYPE,&g); t->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS,&c); t->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND,&r); t->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE,&b); t->GetUINT32(MF_MT_AUDIO_CHANNEL_MASK,&m); printf("  %s: %s %u channels %u Hz %u bits mask %x\n",w,sub(g).c_str(),c,r,b,m); }
static void le(std::vector<BYTE>&v,UINT32 x,int n){ for(int i=0;i<n;i++) v.push_back((BYTE)(x>>(8*i))); }
static HRESULT open(const wchar_t* f,IMFSourceReader** r){ HRESULT h=MFCreateSourceReaderFromURL(f,nullptr,r); if(SUCCEEDED(h)){ (*r)->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS,FALSE); (*r)->SetStreamSelection(MF_SOURCE_READER_FIRST_AUDIO_STREAM,TRUE);} return h; }
int wmain(int n,wchar_t** a){
  CoInitializeEx(nullptr,COINIT_MULTITHREADED); MFStartup(MF_VERSION);
  bool first=true;
  for(int k=2;k<n;k++){
    std::wstring p=a[k],name=p.substr(p.find_last_of(L"\\/")+1); name=name.substr(0,name.rfind(L'.')); printf("%ls\n",name.c_str());
    IMFSourceReader* r=nullptr; HRESULT h=open(p.c_str(),&r); if(FAILED(h)){ printf("  open %08lx\n",h); continue; }
    IMFMediaType* nt=nullptr; r->GetNativeMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM,0,&nt); if(nt) show("native",nt);
    if(first&&nt){ first=false; MFT_REGISTER_TYPE_INFO in{MFMediaType_Audio,MFAudioFormat_MP3}; IMFActivate** act=nullptr; UINT32 c=0; MFTEnumEx(MFT_CATEGORY_AUDIO_DECODER,MFT_ENUM_FLAG_ALL,&in,nullptr,&act,&c);
      for(UINT32 i=0;i<c;i++){ wchar_t* s=nullptr; UINT32 l; act[i]->GetAllocatedString(MFT_FRIENDLY_NAME_Attribute,&s,&l); printf("  decoder: %ls\n",s?s:L"?"); IMFTransform* t=nullptr; if(SUCCEEDED(act[i]->ActivateObject(IID_PPV_ARGS(&t)))){ h=t->SetInputType(0,nt,0); printf("   input %08lx\n",h); for(DWORD j=0;j<40;j++){ IMFMediaType* o=nullptr; if(FAILED(t->GetOutputAvailableType(0,j,&o)))break; show("  offers",o); o->Release(); } t->Release(); } } }
    // The channel counts the reader accepts, then the widest one is read to the end.
    int best=0; bool bf=false;
    for(int fl=0;fl<2;fl++) for(int c: {0,1,2,6}){ IMFSourceReader* q=nullptr; if(FAILED(open(p.c_str(),&q)))continue; IMFMediaType* t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE,fl?MFAudioFormat_Float:MFAudioFormat_PCM); if(c) t->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS,c); h=q->SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM,nullptr,t); UINT32 g=0; IMFMediaType* cur=nullptr; if(SUCCEEDED(h)&&SUCCEEDED(q->GetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM,&cur))){ cur->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS,&g); cur->Release(); if((int)g>=best){best=g;bf=fl!=0;} } printf("  ask %s %d channels: %08lx, get %u\n",fl?"Float":"PCM",c,h,g); t->Release(); q->Release(); }
    if(!best) continue;
    IMFMediaType* t; MFCreateMediaType(&t); t->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Audio); t->SetGUID(MF_MT_SUBTYPE,bf?MFAudioFormat_Float:MFAudioFormat_PCM); t->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS,best); h=r->SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM,nullptr,t);
    IMFMediaType* cur=nullptr; UINT32 ch=0,rate=0,bits=0; auto cty=[&]{ if(cur)cur->Release(); r->GetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM,&cur); cur->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS,&ch); cur->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND,&rate); cur->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE,&bits); show("reads",cur); }; cty();
    std::vector<BYTE> d; for(;;){ DWORD fl=0; IMFSample* s=nullptr; LONGLONG ts=0; h=r->ReadSample(MF_SOURCE_READER_FIRST_AUDIO_STREAM,0,nullptr,&fl,&ts,&s); if(FAILED(h)){printf("  read %08lx\n",h);break;} if(fl&MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) cty(); if(s){ IMFMediaBuffer* b; s->ConvertToContiguousBuffer(&b); BYTE* x; DWORD l; b->Lock(&x,nullptr,&l); d.insert(d.end(),x,x+l); b->Unlock(); b->Release(); s->Release(); } if(fl&MF_SOURCE_READERF_ENDOFSTREAM)break; }
    size_t bs=bits/8, m=d.size()/bs; std::vector<double> e(ch,0.0); std::vector<BYTE> o; o.reserve(m*3+100); int ob=bf?3:2; const char* R="RIFF"; o.insert(o.end(),R,R+4); le(o,(UINT32)(36+m*ob),4); const char* W="WAVEfmt "; o.insert(o.end(),W,W+8); le(o,16,4); le(o,1,2); le(o,ch,2); le(o,rate,4); le(o,rate*ch*ob,4); le(o,ch*ob,2); le(o,ob*8,2); const char* D="data"; o.insert(o.end(),D,D+4); le(o,(UINT32)(m*ob),4);
    for(size_t i=0;i<m;i++){ double v; if(bf){ v=((float*)d.data())[i]; double q=floor(v*8388608+.5); if(q>8388607)q=8388607; if(q<-8388608)q=-8388608; le(o,(UINT32)(INT32)q,3);} else { INT16 s=((INT16*)d.data())[i]; v=s/32768.0; le(o,(UINT16)s,2);} e[i%ch]+=v*v; }
    printf("  %zu samples per channel, level",m/ch); for(UINT32 c=0;c<ch;c++) printf(" %.4f",sqrt(e[c]/(m/ch))); printf("\n");
    std::wstring out=std::wstring(a[1])+L"\\00_"+name+L".wav"; FILE* f; _wfopen_s(&f,out.c_str(),L"wb"); fwrite(o.data(),1,o.size(),f); fclose(f); fflush(stdout);
  }
  return 0; }
