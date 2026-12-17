// Included in the private DXGI build only. Do not load additional DLLs in DllMain.
// An active ReShade identifies other instances by their public ReShadeVersion
// export, even before their entry point has run. Only publish that API on demand.
enum class LightRoute : LONG {
    Pending, Active, ExternalLoaded, ExternalFile, MissingApi, ScanFailed
};
extern "C" {
    __declspec(dllexport) volatile LONG SodiumLightRoute = 0;
    __declspec(dllexport) unsigned SodiumLightVersion() { return 2; }
}
static LightRoute choose_route(bool attaching)
{
    HMODULE modules[2048];
    DWORD size = 0;
    if (!K32EnumProcessModules(GetCurrentProcess(), modules, sizeof(modules), &size) || size > sizeof(modules))
        return LightRoute::ScanFailed;
    for (size_t i = 1; i < size / sizeof(HMODULE); ++i)
    {
        HMODULE mod = modules[i];
        if (mod == g_module_handle) continue;
        // The loader already serializes module lifetime during process attach.
        if (!attaching && !GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                reinterpret_cast<LPCWSTR>(mod), &mod)) continue;
        const bool external = GetProcAddress(mod, "ReShadeVersion") ||
            (GetProcAddress(mod, "ReShadeRegisterAddon") && GetProcAddress(mod, "ReShadeRegisterEvent"));
        if (!attaching) FreeLibrary(mod);
        if (external) return LightRoute::ExternalLoaded;
    }
    const auto dir = g_reshade_dll_path.parent_path();
    for (auto file : {L"d3d11.dll", L"ReShade64.dll", L"GShade64.dll", L"dinput8.dll", L"d3d9.dll"})
        if (GetFileAttributesW((dir / file).c_str()) != INVALID_FILE_ATTRIBUTES)
            return LightRoute::ExternalFile;
    if (GetFileAttributesW((dir / L"SodiumLightApi.dll").c_str()) == INVALID_FILE_ATTRIBUTES)
        return LightRoute::MissingApi;
    return LightRoute::Pending;
}
static bool select_route(bool attaching)
{
    auto mode = choose_route(attaching);
    InterlockedExchange(&SodiumLightRoute, static_cast<LONG>(mode));
    if (mode == LightRoute::Pending) return true;
    reshade::log::message(reshade::log::level::info, "SodiumLight: forwarding DXGI only (route %ld).", SodiumLightRoute);
    return false;
}

// First device/factory creation, never Present. A late external host can win
// until this boundary. Keep the decision stable for the lifetime of the device.
bool sodium_light_active()
{
    if (SodiumLightRoute != 0) return SodiumLightRoute == static_cast<LONG>(LightRoute::Active);
    static INIT_ONCE once = INIT_ONCE_STATIC_INIT;
    InitOnceExecuteOnce(&once, [](PINIT_ONCE, PVOID, PVOID *) -> BOOL {
        if (!select_route(false)) return TRUE;
        const auto api = g_reshade_dll_path.parent_path() / L"SodiumLightApi.dll";
        HMODULE shim = LoadLibraryExW(api.c_str(), nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        const auto registration = GetProcAddress(g_module_handle, "SodiumRegisterAddon");
        if (!shim || !registration || GetProcAddress(shim, "ReShadeRegisterAddon") != registration)
        {
            if (shim) FreeLibrary(shim);
            InterlockedExchange(&SodiumLightRoute, static_cast<LONG>(LightRoute::MissingApi));
            reshade::log::message(reshade::log::level::error, "SodiumLight API unavailable, bypassing effects.");
            return TRUE;
        }
        InterlockedExchange(&SodiumLightRoute, static_cast<LONG>(LightRoute::Active));
        reshade::log::message(reshade::log::level::info, "SodiumLight: DX11 effects active.");
        return TRUE;
    }, nullptr, nullptr);
    return SodiumLightRoute == static_cast<LONG>(LightRoute::Active);
}
