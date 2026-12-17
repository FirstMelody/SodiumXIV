// Build with cl /LD /Od HookFixture.cpp and pass the DLL as LightPanel's third argument.
extern "C" __declspec(dllexport) __declspec(noinline) int AddOne(int input)
{
    volatile int value = input;
    return value + 1;
}
