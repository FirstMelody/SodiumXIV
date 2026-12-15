// SodiumDlssg.dll - SodiumXIV's own DLSS-G kernel backend for RTX 20/30.
//
// NVIDIA's DLSS-G 310.9.16 runtime builds its CUDA kernels with
// NvAPI_D3D12_CreateCuModule, which is handed sm_89 cubins.  Ampere cannot load
// them, so frame generation dies at the first module.  This DLL replaces those
// blobs with sm_86 (and sm_75) images from a kernel pack before they reach the
// driver, keyed by the exact SHA-256 of the original blob.  Everything else -
// CU entry binding, launch chains, NGX exports, Streamline integration - is left
// to the untouched NVIDIA runtime, which is why this backend has no engine pin
// and no per-boot patching.
#include <windows.h>
#include <cstdint>
#include <cstdio>
#include <cstdarg>
#include <cstring>
#include <cstdlib>
#include <cwchar>
#include <string>
#include "PackTable.generated.h"

namespace {

constexpr uint32_t kCreateCuModuleId = 0xAD1A677D;
constexpr uint32_t kCreateCuFunctionId = 0xE2436E22;

HMODULE g_pack;
HMODULE g_nvapi;
void* (__cdecl* g_query)(uint32_t) = nullptr;
void* (__cdecl* g_prevQuery)(uint32_t) = nullptr;
void* g_createModule = nullptr;
void* g_createFunction = nullptr;
bool g_installed = false;

unsigned g_matched = 0;
unsigned g_replaced = 0;
unsigned g_passed = 0;
unsigned g_failed = 0;
int g_lastError = 0;
int g_arch = -1;      // NvPhysicalGpuArchitecture, -1 unknown
int g_imageMode = 0;  // 0 auto, 1 force cubin, 2 force ptx, 3 off

// --- logging -------------------------------------------------------------
wchar_t g_dir[MAX_PATH * 2];
wchar_t g_logPath[MAX_PATH * 2];
SRWLOCK g_logLock = SRWLOCK_INIT;

void logf(const char* fmt, ...) {
    if (!g_logPath[0]) return;
    AcquireSRWLockExclusive(&g_logLock);
    FILE* f = nullptr;
    if (_wfopen_s(&f, g_logPath, L"ab") == 0 && f) {
        SYSTEMTIME t;
        GetLocalTime(&t);
        std::fprintf(f, "%04u-%02u-%02u %02u:%02u:%02u.%03u [%lu] ", t.wYear, t.wMonth,
                     t.wDay, t.wHour, t.wMinute, t.wSecond, t.wMilliseconds,
                     GetCurrentThreadId());
        va_list args;
        va_start(args, fmt);
        std::vfprintf(f, fmt, args);
        va_end(args);
        std::fputc('\n', f);
        std::fclose(f);
    }
    ReleaseSRWLockExclusive(&g_logLock);
}

// --- SHA-256 (FIPS 180-4, compact) ---------------------------------------
struct Sha256 {
    uint32_t h[8];
    uint64_t len;
    unsigned char buf[64];
    size_t fill;

    Sha256() { reset(); }
    void reset() {
        static const uint32_t iv[8] = {0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
                                       0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19};
        std::memcpy(h, iv, sizeof(h));
        len = 0;
        fill = 0;
    }
    static uint32_t ror(uint32_t x, int n) { return (x >> n) | (x << (32 - n)); }
    void block(const unsigned char* p) {
        static const uint32_t k[64] = {
            0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1,
            0x923f82a4, 0xab1c5ed5, 0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3,
            0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174, 0xe49b69c1, 0xefbe4786,
            0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
            0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147,
            0x06ca6351, 0x14292967, 0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13,
            0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85, 0xa2bfe8a1, 0xa81a664b,
            0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
            0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a,
            0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208,
            0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2};
        uint32_t w[64];
        for (int i = 0; i < 16; ++i)
            w[i] = (uint32_t(p[i * 4]) << 24) | (uint32_t(p[i * 4 + 1]) << 16) |
                   (uint32_t(p[i * 4 + 2]) << 8) | uint32_t(p[i * 4 + 3]);
        for (int i = 16; i < 64; ++i) {
            uint32_t s0 = ror(w[i - 15], 7) ^ ror(w[i - 15], 18) ^ (w[i - 15] >> 3);
            uint32_t s1 = ror(w[i - 2], 17) ^ ror(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint32_t a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
        for (int i = 0; i < 64; ++i) {
            uint32_t s1 = ror(e, 6) ^ ror(e, 11) ^ ror(e, 25);
            uint32_t ch = (e & f) ^ (~e & g);
            uint32_t t1 = hh + s1 + ch + k[i] + w[i];
            uint32_t s0 = ror(a, 2) ^ ror(a, 13) ^ ror(a, 22);
            uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
            uint32_t t2 = s0 + maj;
            hh = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
        }
        h[0] += a; h[1] += b; h[2] += c; h[3] += d;
        h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
    }
    void update(const void* data, size_t n) {
        auto p = static_cast<const unsigned char*>(data);
        len += n;
        while (n) {
            size_t take = 64 - fill;
            if (take > n) take = n;
            std::memcpy(buf + fill, p, take);
            fill += take; p += take; n -= take;
            if (fill == 64) { block(buf); fill = 0; }
        }
    }
    void final(unsigned char out[32]) {
        uint64_t bits = len * 8;
        unsigned char pad = 0x80;
        update(&pad, 1);
        unsigned char zero = 0;
        while (fill != 56) update(&zero, 1);
        unsigned char tail[8];
        for (int i = 0; i < 8; ++i) tail[i] = (unsigned char)(bits >> (56 - i * 8));
        update(tail, 8);
        for (int i = 0; i < 8; ++i) {
            out[i * 4] = (unsigned char)(h[i] >> 24);
            out[i * 4 + 1] = (unsigned char)(h[i] >> 16);
            out[i * 4 + 2] = (unsigned char)(h[i] >> 8);
            out[i * 4 + 3] = (unsigned char)h[i];
        }
    }
};

// --- kernel pack images ---------------------------------------------------
struct Image {
    const void* data;
    size_t size;
    bool ptx;
};

Image g_images[SODIUM_PACK_KERNELS];
SRWLOCK g_imageLock = SRWLOCK_INIT;

bool loadImage(unsigned short resourceId, Image& out) {
    if (!g_pack || !resourceId) return false;
    HRSRC res = FindResourceW(g_pack, MAKEINTRESOURCEW(resourceId), MAKEINTRESOURCEW(10));
    if (!res) return false;
    DWORD size = SizeofResource(g_pack, res);
    void* data = LockResource(LoadResource(g_pack, res));
    if (!data || !size) return false;
    out.data = data;
    out.size = size;
    const auto* bytes = static_cast<const unsigned char*>(data);
    out.ptx = !(size >= 4 && bytes[0] == 0x7f && bytes[1] == 'E' && bytes[2] == 'L' &&
                bytes[3] == 'F');
    return true;
}

int indexOf(const unsigned char sha[32]) {
    int lo = 0, hi = SODIUM_PACK_KERNELS - 1;
    while (lo <= hi) {
        int mid = (lo + hi) / 2;
        int cmp = std::memcmp(sha, kPackKernels[mid].sha, 32);
        if (!cmp) return mid;
        if (cmp < 0) hi = mid - 1; else lo = mid + 1;
    }
    return -1;
}

bool queryArch() {
    auto enumGpus = reinterpret_cast<int(__cdecl*)(void**, uint32_t*)>(g_prevQuery(0xE5AC921F));
    auto getArch = reinterpret_cast<int(__cdecl*)(void*, void*)>(g_prevQuery(0xD8265D24));
    if (!enumGpus || !getArch) {
        logf("arch query unavailable: enum=%p getArch=%p", enumGpus, getArch);
        return false;
    }
    auto initFn = reinterpret_cast<int(__cdecl*)()>(g_prevQuery(0x0150E828));
    if (initFn) initFn();
    void* gpus[64]{};
    uint32_t count = 64;
    int erc = enumGpus(gpus, &count);
    if (erc != 0 || !count) {
        logf("EnumPhysicalGPUs failed: rc=%d count=%u", erc, count);
        return false;
    }
    alignas(8) unsigned char info[16]{};
    *reinterpret_cast<uint32_t*>(info) = 16 | (2u << 16);
    int arc = getArch(gpus[0], info);
    if (arc != 0) {
        logf("GetArchInfo failed: rc=%d", arc);
        return false;
    }
    g_arch = *reinterpret_cast<uint32_t*>(info + 4);
    return true;
}

const Image* replacementFor(const void* blob, size_t size) {
    if (!blob || size < 64) return nullptr;
    Sha256 sha;
    sha.update(blob, size);
    unsigned char digest[32];
    sha.final(digest);
    int i = indexOf(digest);
    if (i < 0) return nullptr;
    ++g_matched;
    if (kPackKernels[i].bytes != size) {
        logf("blob %02x%02x%02x%02x size %zu != manifest %u (continuing)",
             digest[0], digest[1], digest[2], digest[3], size, kPackKernels[i].bytes);
    }
    Image* slot = &g_images[i];
    if (!slot->data) {
        AcquireSRWLockExclusive(&g_imageLock);
        if (!slot->data) {
            const PackKernel& k = kPackKernels[i];
            bool turing = g_arch == 0x160;
            unsigned short cubin = turing ? k.cubin75 : k.cubin86;
            unsigned short ptx = turing ? k.ptx75 : k.ptx86;
            bool wantCubin = g_imageMode == 1 ||
                             (g_imageMode == 0 && (g_arch == 0x170 || g_arch == 0x160));
            Image img{};
            if ((wantCubin && loadImage(cubin, img)) || loadImage(ptx, img) ||
                loadImage(cubin, img)) {
                *slot = img;
                logf("kernel %s -> image %s (%zu bytes)", k.entry, img.ptx ? "ptx" : "cubin", img.size);
            } else {
                logf("kernel %s has no loadable image", k.entry);
            }
        }
        ReleaseSRWLockExclusive(&g_imageLock);
    }
    if (!slot->data) return nullptr;
    return slot;
}

int __cdecl createCuModule(void* device, const void* blob, uint32_t size, void** module) {
    auto call = reinterpret_cast<int(__cdecl*)(void*, const void*, uint32_t,
                                               void**)>(g_createModule);
    // NGX probes the CUDA stub with a null out pointer; the real driver writes
    // through it unconditionally and crashes. Report "invalid argument" so the
    // probe still counts the API as present (anything but NO_IMPLEMENTATION).
    if (!device || !blob || !size || !module) {
        ++g_passed;
        return -14;
    }
    const void* useBlob = blob;
    uint32_t useSize = size;
    static thread_local char* ptxCopy = nullptr;
    static thread_local size_t ptxSize = 0;
    if (g_imageMode != 3 && g_arch != 0x190 && g_arch != 0x1b0) {
        if (const Image* img = replacementFor(blob, size)) {
            if (img->ptx) {
                // PTX images are handed to CreateCuModule as text; the driver JIT
                // compiles them for the physical architecture, which keeps the
                // same pack usable on sm_75 and sm_86 alike.
                if (ptxSize < img->size + 1) {
                    free(ptxCopy);
                    ptxCopy = static_cast<char*>(malloc(img->size + 1));
                    ptxSize = ptxCopy ? img->size + 1 : 0;
                }
                if (ptxCopy) {
                    std::memcpy(ptxCopy, img->data, img->size);
                    ptxCopy[img->size] = '\0';
                    useBlob = ptxCopy;
                }
            } else {
                useBlob = img->data;
            }
            useSize = static_cast<uint32_t>(img->size);
            ++g_replaced;
        } else {
            ++g_passed;
        }
    } else {
        ++g_passed;
    }
    int rc = call(device, useBlob, useSize, module);
    if (rc != 0) {
        ++g_failed;
        g_lastError = rc;
        logf("CreateCuModule failed: %d (blob %zu bytes, %s)", rc, useSize,
             useBlob == blob ? "original" : "pack");
    }
    return rc;
}

int __cdecl createCuFunction(void* device, void* module, const char* entry, void** function) {
    auto call = reinterpret_cast<int(__cdecl*)(void*, void*, const char*,
                                               void**)>(g_createFunction);
    if (!device || !module || !entry || !function) {
        ++g_passed;
        return -14;
    }
    return call(device, module, entry, function);
}

void* __cdecl hookQuery(uint32_t id) {
    if (id == kCreateCuModuleId) {
        if (!g_createModule) g_createModule = g_prevQuery(id);
        if (g_createModule) return reinterpret_cast<void*>(&createCuModule);
    }
    if (id == kCreateCuFunctionId) {
        if (!g_createFunction) g_createFunction = g_prevQuery(id);
        if (g_createFunction) return reinterpret_cast<void*>(&createCuFunction);
    }
    return g_prevQuery(id);
}

bool patchQueryInterface() {
    if (!g_nvapi) {
        g_nvapi = GetModuleHandleW(L"nvapi64.dll");
        if (!g_nvapi) g_nvapi = LoadLibraryW(L"nvapi64.dll");
    }
    if (!g_nvapi) return false;
    auto qif = reinterpret_cast<void* (__cdecl*)(uint32_t)>(
        GetProcAddress(g_nvapi, "nvapi_QueryInterface"));
    if (!qif) return false;
    uintptr_t base = reinterpret_cast<uintptr_t>(g_nvapi);
    uint32_t qifRva = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(qif) - base);
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(g_nvapi);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    auto dirRva = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT].VirtualAddress;
    auto exp = reinterpret_cast<IMAGE_EXPORT_DIRECTORY*>(base + dirRva);
    auto funcs = reinterpret_cast<uint32_t*>(base + exp->AddressOfFunctions);
    uint32_t* slot = nullptr;
    for (DWORD i = 0; i < exp->NumberOfFunctions; ++i) {
        if (funcs[i] != qifRva) continue;
        slot = &funcs[i];
        break;
    }
    if (!slot) return false;
    // Another in-process installer (the architecture spoof from Runtime.h, or a
    // previous load of this DLL) may already own the slot. Take over its stub
    // so both layers stay in the chain instead of one silently winning.
    auto first = reinterpret_cast<uint8_t*>(base + *slot);
    if (first[0] == 0xFF && first[1] == 0x25) {
        if (first == reinterpret_cast<uint8_t*>(&hookQuery)) return true;
        g_prevQuery = reinterpret_cast<void* (__cdecl*)(uint32_t)>(
            *reinterpret_cast<uint64_t*>(first + 6));
        DWORD old = 0;
        if (!VirtualProtect(first, 14, PAGE_EXECUTE_READWRITE, &old)) return false;
        *reinterpret_cast<uint64_t*>(first + 6) = reinterpret_cast<uint64_t>(&hookQuery);
        VirtualProtect(first, 14, old, &old);
        FlushInstructionCache(GetCurrentProcess(), first, 14);
        g_query = qif;
        return true;
    }
    uint8_t* stub = nullptr;
    for (uintptr_t off = 0x100000; off < 0xFFFF0000ull; off += 0x100000) {
        stub = reinterpret_cast<uint8_t*>(VirtualAlloc(reinterpret_cast<void*>(base + off), 0x1000,
                                                       MEM_RESERVE | MEM_COMMIT,
                                                       PAGE_EXECUTE_READWRITE));
        if (stub) break;
    }
    if (!stub) return false;
    stub[0] = 0xFF;
    stub[1] = 0x25;
    *reinterpret_cast<uint32_t*>(stub + 2) = 0;
    *reinterpret_cast<uint64_t*>(stub + 6) = reinterpret_cast<uint64_t>(&hookQuery);
    FlushInstructionCache(GetCurrentProcess(), stub, 14);
    DWORD old = 0;
    if (!VirtualProtect(slot, sizeof(*slot), PAGE_READWRITE, &old)) {
        VirtualFree(stub, 0, MEM_RELEASE);
        return false;
    }
    *slot = static_cast<uint32_t>(reinterpret_cast<uint8_t*>(stub) - reinterpret_cast<uint8_t*>(g_nvapi));
    VirtualProtect(slot, sizeof(*slot), old, &old);
    FlushInstructionCache(GetCurrentProcess(), slot, sizeof(*slot));
    g_query = qif;
    g_prevQuery = qif;
    return true;
}

void initLogPath() {
    wchar_t path[MAX_PATH * 2]{};
    if (!GetModuleFileNameW(nullptr, path, MAX_PATH * 2)) return;
    // Use the module that contains this code, not the host executable.
    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                           GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       reinterpret_cast<LPCWSTR>(&initLogPath), &self);
    if (self) GetModuleFileNameW(self, path, MAX_PATH * 2);
    wchar_t* slash = std::wcsrchr(path, L'\\');
    if (!slash) return;
    *(slash + 1) = L'\0';
    wcscpy_s(g_dir, path);
    wcscpy_s(g_logPath, path);
    wcscat_s(g_logPath, L"SodiumDlssg.log");
}

// --- provider architecture declaration ------------------------------------
// The DLSS-G provider declares Ada (0x190) as its minimum architecture in two
// places. NGX core compares the physical GPU architecture against both, so an
// RTX 20/30 host is refused unless the provider is rewritten to report the
// physical architecture (Ampere 0x170, Turing 0x160).
bool patchByte(uint8_t* p, uint8_t value) {
    DWORD old = 0;
    if (!VirtualProtect(p, 1, PAGE_EXECUTE_READWRITE, &old)) return false;
    *p = value;
    VirtualProtect(p, 1, old, &old);
    FlushInstructionCache(GetCurrentProcess(), p, 1);
    return true;
}

size_t providerCodeLimit(HMODULE provider, uint8_t* fn) {
    auto base = reinterpret_cast<uint8_t*>(provider);
    if (fn < base) return 0;
    uintptr_t rva = fn - base;
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    if (rva >= nt->OptionalHeader.SizeOfImage) return 0;
    size_t limit = nt->OptionalHeader.SizeOfImage - rva;
    return limit > 0x400 ? 0x400 : limit;
}

uint8_t* findRequirementsImmediate(HMODULE provider, const char* exportName) {
    auto fn = reinterpret_cast<uint8_t*>(GetProcAddress(provider, exportName));
    if (!fn) return nullptr;
    size_t size = providerCodeLimit(provider, fn);
    if (size < 16) return nullptr;
    for (size_t i = 0; i + 8 <= size; ++i) {
        if (fn[i] != 0xC7 || fn[i + 1] != 0x44 || fn[i + 2] != 0x24) continue;
        uint32_t feature = 0;
        std::memcpy(&feature, fn + i + 4, 4);
        if (feature != 0x0Bu) continue;
        uint8_t disp = fn[i + 3];
        for (size_t j = i + 8; j + 8 <= size; ++j) {
            if (fn[j] != 0xC7 || fn[j + 1] != 0x44 || fn[j + 2] != 0x24) continue;
            if (fn[j + 3] != static_cast<uint8_t>(disp + 4)) continue;
            uint32_t arch = 0;
            std::memcpy(&arch, fn + j + 4, 4);
            if (arch == 0x190u || arch == 0x170u || arch == 0x160u) return fn + j + 4;
        }
    }
    return nullptr;
}

void declareProviderArch() {
    if (g_arch != 0x170 && g_arch != 0x160) {
        logf("provider arch: skip (arch=0x%x)", g_arch);
        return;
    }
    HMODULE provider = GetModuleHandleW(L"nvngx_dlssg.dll");
    if (!provider && g_dir[0]) {
        std::wstring path = std::wstring(g_dir) + L"nvngx_dlssg.dll";
        provider = LoadLibraryExW(path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    }
    if (!provider) {
        logf("provider arch: nvngx_dlssg.dll not available");
        return;
    }
    uint32_t target = static_cast<uint32_t>(g_arch);
    uint8_t low = static_cast<uint8_t>(target);
    auto exp = reinterpret_cast<uint8_t*>(GetProcAddress(provider, "NVSDK_NGX_GetGPUArchitecture"));
    if (exp && exp[0] == 0xB8 && exp[5] == 0xC3) {
        uint32_t value = 0;
        std::memcpy(&value, exp + 1, 4);
        if (value == 0x190u) {
            if (patchByte(exp + 1, low)) logf("provider arch: GetGPUArchitecture 0x190 -> 0x%x", target);
            else logf("provider arch: GetGPUArchitecture patch failed");
        } else if (value == target) {
            logf("provider arch: GetGPUArchitecture already 0x%x", target);
        } else {
            logf("provider arch: GetGPUArchitecture unexpected 0x%x", value);
        }
    } else {
        logf("provider arch: NVSDK_NGX_GetGPUArchitecture export missing/unexpected");
    }
    const char* names[] = {"NVSDK_NGX_D3D12_GetFeatureRequirements",
                           "NVSDK_NGX_VULKAN_GetFeatureRequirements"};
    for (const char* name : names) {
        uint8_t* imm = findRequirementsImmediate(provider, name);
        if (!imm) {
            logf("provider arch: %s requirement immediate not found", name);
            continue;
        }
        uint32_t value = 0;
        std::memcpy(&value, imm, 4);
        if (value == target) {
            logf("provider arch: %s already 0x%x", name, target);
        } else if (value == 0x190u) {
            if (patchByte(imm, low)) logf("provider arch: %s 0x190 -> 0x%x", name, target);
            else logf("provider arch: %s patch failed", name);
        } else {
            logf("provider arch: %s unexpected 0x%x", name, value);
        }
    }
}

}  // namespace

extern "C" __declspec(dllexport) int __cdecl SodiumDlssg_Install(const wchar_t* packPath) {
    if (g_installed) return 0;
    initLogPath();
    if (!packPath || !*packPath) return -1;
    g_pack = LoadLibraryExW(packPath, nullptr,
                            LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
    if (!g_pack) {
        logf("cannot load kernel pack: %ls", packPath);
        return -2;
    }
    if (!patchQueryInterface()) {
        logf("cannot hook nvapi_QueryInterface");
        return -3;
    }
    queryArch();
    declareProviderArch();
    const wchar_t* mode = _wgetenv(L"SODIUM_DLSSG_IMAGE");
    if (mode) {
        if (!_wcsicmp(mode, L"cubin")) g_imageMode = 1;
        else if (!_wcsicmp(mode, L"ptx")) g_imageMode = 2;
        else if (!_wcsicmp(mode, L"off")) g_imageMode = 3;
    }
    logf("installed: pack=%ls model=%s arch=0x%x mode=%d", packPath, SODIUM_PACK_MODEL, g_arch,
         g_imageMode);
    g_installed = true;
    return 0;
}

extern "C" __declspec(dllexport) void __cdecl SodiumDlssg_GetStats(unsigned* matched,
                                                                   unsigned* replaced,
                                                                   unsigned* passed,
                                                                   unsigned* failed,
                                                                   int* lastError,
                                                                   int* arch) {
    if (matched) *matched = g_matched;
    if (replaced) *replaced = g_replaced;
    if (passed) *passed = g_passed;
    if (failed) *failed = g_failed;
    if (lastError) *lastError = g_lastError;
    if (arch) *arch = g_arch;
}
