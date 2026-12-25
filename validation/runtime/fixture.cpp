// Exercise only the private lab's known paths. A one-byte selector simulates differing runtime conditions.
#include <windows.h>
#include <cstdio>
#include <string>

int main() {
    char mode = static_cast<char>(getchar());
    wchar_t exe[MAX_PATH];
    DWORD n = GetModuleFileNameW(nullptr, exe, MAX_PATH);
    if (!n || n >= MAX_PATH) return 91;
    std::wstring root(exe, n);
    root.resize(root.find_last_of(L'\\'));
    const wchar_t* folder = mode == 'C' ? L"alias" : mode == 'X' ? L"outside" :
                            mode == 'A' || mode == 'N' ? L"good" : L"other";
    if (mode == 'X') root.resize(root.find_last_of(L'\\'));
    const auto path = root + L"\\" + folder + L"\\LabCalc.dll";
    HMODULE lib = LoadLibraryW(path.c_str());
    if (!lib) return 92;
    auto fn = reinterpret_cast<int(*)()>(GetProcAddress(lib, "lab_value"));
    if (!fn) return 93;
    int value = fn();
    if (mode == 'U') { FreeLibrary(lib); lib = nullptr; }
    bool ok = value == 42 && mode != 'N';
    printf("%d\n", value);
    fflush(stdout);
    if (mode != 'Q') getchar(); // Controlled checkpoint except for the fast-exit case.
    if (lib) FreeLibrary(lib);
    return ok ? 0 : 1;
}
