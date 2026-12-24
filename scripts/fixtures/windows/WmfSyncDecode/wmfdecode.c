/* Decodes .wma and .asf files with the synchronous reader of the Windows Media Format runtime (wmvcore.dll) and writes the samples as WAV files, on
   any Windows from XP SP2 on. A black box: only the runtime's public functions are called, and only its samples, results and file versions are written.

     wmfdecode.exe [input folder] [output folder]     defaults: "files" beside the program, "results-<version of wmvcore.dll>" beside the program

   A second process of the same program decodes the files; when one crashes it or takes longer than a minute, the next file starts a new process, so that
   file only is lost. The exit code is 2 where files were lost.
   Build: i686-w64-mingw32-gcc -O2 -Wall -static-libgcc -o wmfdecode.exe wmfdecode.c -lole32 -lversion */
#define COBJMACROS
#define _WIN32_WINNT 0x0501
#define INITGUID
#include <windows.h>
#include <mmreg.h>
#include <stdio.h>
#include <string.h>
#include <wmsdkidl.h>

#ifndef NS_E_NO_MORE_SAMPLES
#define NS_E_NO_MORE_SAMPLES ((HRESULT)0xC00D0BCFL)
#endif

typedef HRESULT (WINAPI *CreateSyncReader)(IUnknown *, DWORD, IWMSyncReader **);

static const GUID AudioType = { 0x73647561, 0x0000, 0x0010, { 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 } };

static void version_of(const char *path, char *text)
{
    DWORD handle, size = GetFileVersionInfoSizeA(path, &handle);
    VS_FIXEDFILEINFO *info; UINT length; void *data;
    strcpy(text, "none");
    if (size == 0 || (data = malloc(size)) == NULL) return;
    if (GetFileVersionInfoA(path, 0, size, data) && VerQueryValueA(data, "\\", (void **)&info, &length))
        sprintf(text, "%u.%u.%u.%u", (unsigned)HIWORD(info->dwFileVersionMS), (unsigned)LOWORD(info->dwFileVersionMS), (unsigned)HIWORD(info->dwFileVersionLS), (unsigned)LOWORD(info->dwFileVersionLS));
    free(data);
}

static void system_version(const char *name, char *text)
{
    char path[MAX_PATH + 40];
    UINT n = GetSystemDirectoryA(path, MAX_PATH);
    path[n] = '\\'; strcpy(path + n + 1, name);
    version_of(path, text);
}

static void put(FILE *f, unsigned value, int bytes) { while (bytes-- > 0) { fputc((int)(value & 255), f); value >>= 8; } }

static void header(FILE *f, const WAVEFORMATEX *w, unsigned bytes)
{
    fseek(f, 0, SEEK_SET);
    fwrite("RIFF", 1, 4, f); put(f, bytes + 36, 4); fwrite("WAVEfmt ", 1, 8, f); put(f, 16, 4);
    put(f, w->wFormatTag == WAVE_FORMAT_IEEE_FLOAT ? 3 : 1, 2); put(f, w->nChannels, 2); put(f, w->nSamplesPerSec, 4); put(f, w->nAvgBytesPerSec, 4); put(f, w->nBlockAlign, 2); put(f, w->wBitsPerSample, 2);
    fwrite("data", 1, 4, f); put(f, bytes, 4);
}

/* Decodes one file; the record is one line of the log, complete before anything of the runtime is torn down. */
static void one(const char *input, const char *output, const char *log)
{
    HRESULT hr; IWMSyncReader *reader = NULL; IWMProfile *profile = NULL; IWMStreamConfig *config = NULL; IWMOutputMediaProps *props = NULL;
    HMODULE module; CreateSyncReader create; WCHAR wide[MAX_PATH]; WORD stream = 0; DWORD outputs = 0, output_number = 0, size = 0, streams = 0, i;
    WM_MEDIA_TYPE *type = NULL; WAVEFORMATEX w; FILE *f = NULL, *l; unsigned bytes = 0, buffers = 0, resets = 0; const char *step = "load"; const char *name = strrchr(input, '\\');
    const char *modules[] = { "wmspdmod.dll", "wmadmod.dll", "wmadmoe.dll", "wmspdmoe.dll" }; char used[200] = "";
    QWORD first = 0;

    if ((l = fopen(log, "a")) == NULL) return;
    fprintf(l, "%s\t", name ? name + 1 : input); fflush(l);
    memset(&w, 0, sizeof w);
    module = LoadLibraryA("wmvcore.dll");
    if (module == NULL) { hr = HRESULT_FROM_WIN32(GetLastError()); goto done; }
    create = (CreateSyncReader)(void *)GetProcAddress(module, "WMCreateSyncReader");
    if (create == NULL) { hr = HRESULT_FROM_WIN32(GetLastError()); goto done; }
    step = "create"; if (FAILED(hr = create(NULL, 0, &reader))) goto done;
    step = "path"; if (MultiByteToWideChar(CP_ACP, 0, input, -1, wide, MAX_PATH) == 0) { hr = HRESULT_FROM_WIN32(GetLastError()); goto done; }
    step = "open"; if (FAILED(hr = IWMSyncReader_Open(reader, wide))) goto done;
    step = "profile"; if (FAILED(hr = IWMSyncReader_QueryInterface(reader, &IID_IWMProfile, (void **)&profile))) goto done;
    if (FAILED(hr = IWMProfile_GetStreamCount(profile, &streams))) goto done;
    for (i = 0; i < streams && stream == 0; i++) {
        GUID kind; WORD number;
        if (FAILED(hr = IWMProfile_GetStream(profile, i, &config))) goto done;
        if (SUCCEEDED(IWMStreamConfig_GetStreamType(config, &kind)) && IsEqualGUID(&kind, &AudioType) && SUCCEEDED(IWMStreamConfig_GetStreamNumber(config, &number))) stream = number;
        IWMStreamConfig_Release(config); config = NULL;
    }
    step = "stream"; if (stream == 0) { hr = E_FAIL; goto done; }
    if (FAILED(hr = IWMSyncReader_GetOutputCount(reader, &outputs))) goto done;
    step = "select"; if (FAILED(hr = IWMSyncReader_SetReadStreamSamples(reader, stream, FALSE))) goto done;
    step = "output"; if (FAILED(hr = IWMSyncReader_GetOutputNumberForStream(reader, stream, &output_number))) goto done;
    step = "format"; if (FAILED(hr = IWMSyncReader_GetOutputProps(reader, output_number, &props))) goto done;
    if (FAILED(hr = IWMOutputMediaProps_GetMediaType(props, NULL, &size))) goto done;
    if ((type = malloc(size)) == NULL) { hr = E_OUTOFMEMORY; goto done; }
    if (FAILED(hr = IWMOutputMediaProps_GetMediaType(props, type, &size))) goto done;
    if (type->cbFormat < 16) { hr = E_FAIL; goto done; }
    memcpy(&w, type->pbFormat, type->cbFormat < sizeof w ? type->cbFormat : sizeof w);
    step = "write"; if ((f = fopen(output, "wb")) == NULL) { hr = E_FAIL; goto done; }
    header(f, &w, 0);
    step = "read";
    for (;;) {
        INSSBuffer *buffer = NULL; QWORD time = 0, duration = 0; DWORD flags = 0, number = 0, length = 0; WORD got = 0; BYTE *data;
        hr = IWMSyncReader_GetNextSample(reader, stream, &buffer, &time, &duration, &flags, &number, &got);
        if (FAILED(hr)) break;
        if (buffers++ == 0) first = time;
        if (flags & WM_SF_DISCONTINUITY) resets++;
        if (SUCCEEDED(INSSBuffer_GetBufferAndLength(buffer, &data, &length))) { fwrite(data, 1, length, f); bytes += length; }
        INSSBuffer_Release(buffer);
        if (bytes > 200000000u) { step = "limit"; break; }
    }
    if (hr == NS_E_NO_MORE_SAMPLES) step = "end";
    header(f, &w, bytes); fclose(f);
    for (i = 0; i < sizeof modules / sizeof *modules; i++) {
        HMODULE m = GetModuleHandleA(modules[i]);
        if (m != NULL) { char path[MAX_PATH], text[60]; GetModuleFileNameA(m, path, MAX_PATH); version_of(path, text); sprintf(used + strlen(used), "%s%s %s", *used ? ", " : "", modules[i], text); }
    }
done:
    fprintf(l, "%s\t0x%08X\t%u Hz\t%u ch\t%u bits\t%u samples\t%u buffers\t%u discontinuities\tfirst %u\t%s\n", step, (unsigned)hr, (unsigned)w.nSamplesPerSec, w.nChannels, w.wBitsPerSample,
            w.nBlockAlign ? bytes / w.nBlockAlign : 0, buffers, resets, (unsigned)first, used);
    fclose(l);
    free(type);
    if (config != NULL) IWMStreamConfig_Release(config);
    if (props != NULL) IWMOutputMediaProps_Release(props);
    if (profile != NULL) IWMProfile_Release(profile);
    if (reader != NULL) { IWMSyncReader_Close(reader); IWMSyncReader_Release(reader); }
}

static int is_media(const char *name)
{
    const char *dot = strrchr(name, '.');
    return dot != NULL && (lstrcmpiA(dot, ".wma") == 0 || lstrcmpiA(dot, ".asf") == 0);
}

/* Decodes the media files of a folder from the start-th on, in the folder's own order; *progress is the number of the file being decoded, counted from 1. */
static int decode_from(const char *input, const char *output, const char *log, LONG start, LONG volatile *progress)
{
    WIN32_FIND_DATAA found; HANDLE search; char pattern[MAX_PATH + 24], from[2 * MAX_PATH + 24], to[2 * MAX_PATH + 100]; LONG number = 0;
    sprintf(pattern, "%s\\*.*", input);
    CoInitialize(NULL);
    if ((search = FindFirstFileA(pattern, &found)) == INVALID_HANDLE_VALUE) return 4;
    do {
        if (!is_media(found.cFileName) || ++number < start) continue;
        InterlockedExchange((LONG *)progress, number);
        sprintf(from, "%s\\%s", input, found.cFileName); sprintf(to, "%s\\%s.wav", output, found.cFileName);
        one(from, to, log);
        if (number % 50 == 0) printf("%ld files done\n", (long)number);
    } while (FindNextFileA(search, &found));
    TerminateProcess(GetCurrentProcess(), 0);
    return 0;
}

int main(int argc, char **argv)
{
    char self[MAX_PATH], folder[MAX_PATH], input[MAX_PATH + 16], output[MAX_PATH + 80], pattern[MAX_PATH + 24], log[MAX_PATH + 96], text[60], shared[60], command[8 * MAX_PATH];
    const char *dlls[] = { "wmvcore.dll", "wmspdmod.dll", "wmadmod.dll", "wmasf.dll", "wmp.dll" };
    WIN32_FIND_DATAA found; HANDLE search, mapping; OSVERSIONINFOEXA os; FILE *l; LONG count = 0, lost = 0, start = 1; LONG volatile *progress; unsigned i;

    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    if (argc == 7 && strcmp(argv[1], "--from") == 0) {
        if ((mapping = OpenFileMappingA(FILE_MAP_ALL_ACCESS, FALSE, argv[6])) == NULL || (progress = MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(LONG))) == NULL) return 5;
        return decode_from(argv[2], argv[3], argv[4], atol(argv[5]), progress);
    }
    GetModuleFileNameA(NULL, self, MAX_PATH);
    strcpy(folder, self); *strrchr(folder, '\\') = 0;
    system_version("wmvcore.dll", text);
    if (strlen(folder) > 120) { printf("Please move the folder to a shorter path, such as C:\\wmatest.\n"); getchar(); return 1; }
    if ((argc > 1 && strlen(argv[1]) > 120) || (argc > 2 && strlen(argv[2]) > 120)) { printf("The paths may have 120 characters at most.\n"); return 1; }
    if (argc > 1) strcpy(input, argv[1]); else sprintf(input, "%s\\files", folder);
    if (argc > 2) strcpy(output, argv[2]); else sprintf(output, "%s\\results-%s", folder, text);
    if (!CreateDirectoryA(output, NULL)) { printf("The results folder cannot be made or exists already:\n%s\nRename or remove it and start again.\n", output); if (argc < 2) getchar(); return 1; }
    sprintf(log, "%s\\log.txt", output);
    if ((l = fopen(log, "w")) == NULL) { printf("Cannot write %s\n", log); if (argc < 2) getchar(); return 1; }
    memset(&os, 0, sizeof os); os.dwOSVersionInfoSize = sizeof os; GetVersionExA((OSVERSIONINFOA *)&os);
    fprintf(l, "# Windows %u.%u.%u, service pack %u.%u\n", (unsigned)os.dwMajorVersion, (unsigned)os.dwMinorVersion, (unsigned)os.dwBuildNumber, os.wServicePackMajor, os.wServicePackMinor);
    for (i = 0; i < sizeof dlls / sizeof *dlls; i++) { system_version(dlls[i], text); fprintf(l, "# %s %s\n", dlls[i], text); printf("%s %s\n", dlls[i], text); }
    fclose(l);
    sprintf(pattern, "%s\\*.*", input);
    if ((search = FindFirstFileA(pattern, &found)) == INVALID_HANDLE_VALUE) { printf("No files in %s\n", input); if (argc < 2) getchar(); return 1; }
    do { if (is_media(found.cFileName)) count++; } while (FindNextFileA(search, &found));
    FindClose(search);
    printf("%ld files\n", (long)count);
    sprintf(shared, "wmfdecode-%u", (unsigned)GetCurrentProcessId());
    if ((mapping = CreateFileMappingA(INVALID_HANDLE_VALUE, NULL, PAGE_READWRITE, 0, sizeof(LONG), shared)) == NULL || (progress = MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(LONG))) == NULL) {
        printf("No shared memory\n"); if (argc < 2) getchar(); return 1;
    }
    while (start <= count) {
        STARTUPINFOA info; PROCESS_INFORMATION process; DWORD code = 0, since = GetTickCount(); LONG last;
        *progress = start; last = start;
        sprintf(command, "\"%s\" --from \"%s\" \"%s\" \"%s\" %ld %s", self, input, output, log, (long)start, shared);
        memset(&info, 0, sizeof info); info.cb = sizeof info;
        if (!CreateProcessA(self, command, NULL, NULL, FALSE, 0, NULL, NULL, &info, &process)) { printf("Cannot start the decoder process\n"); lost = count - start + 1; break; }
        while (WaitForSingleObject(process.hProcess, 200) == WAIT_TIMEOUT) {
            if (*progress != last) { last = *progress; since = GetTickCount(); }
            else if (GetTickCount() - since > 60000) { TerminateProcess(process.hProcess, 99); WaitForSingleObject(process.hProcess, 5000); break; }
        }
        GetExitCodeProcess(process.hProcess, &code);
        CloseHandle(process.hThread); CloseHandle(process.hProcess);
        if (code == 0 && *progress >= count) break;
        lost++;
        if ((l = fopen(log, "a")) != NULL) { fprintf(l, "\n# file %ld stopped the process with 0x%08X\n", (long)*progress, (unsigned)code); fclose(l); }
        start = *progress + 1;
    }
    printf("\nFinished: %ld files, %ld of them stopped early.\nThe results are in:\n%s\n", (long)count, (long)lost, output);
    if (argc < 2) { printf("\nPress Enter to close this window.\n"); getchar(); }
    return lost == 0 ? 0 : 2;
}
