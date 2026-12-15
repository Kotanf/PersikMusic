#include <windows.h>
#include <commctrl.h>
#include <shobjidl.h>
#include <propkey.h>
#include <propvarutil.h>
#include <wrl/client.h>
using Microsoft::WRL::ComPtr;

namespace {
constexpr UINT FirstButton = 0x6530;
constexpr const wchar_t* Labels[] = {L"Предыдущий трек", L"Воспроизведение или пауза", L"Следующий трек"};
constexpr const wchar_t* Commands[] = {L"--previous", L"--play-pause", L"--next"};
using Click = void(__stdcall*)(int);

HICON MediaIcon(int index) {
    // Monochrome invert mask keeps the glyph visible on light and dark taskbars.
    WORD mask[16], pixels[16]{};
    for (int y = 0; y < 16; ++y) {
        for (int x = 0; x < 16; ++x) {
            int u = index == 0 ? 15 - x : x;
            int edge = y < 8 ? y - 2 : 13 - y;
            if (edge >= 0 && ((u >= 3 && u <= 3 + edge * 2) ||
                (index != 1 && u >= 12 && u <= 13))) pixels[y] |= 0x8000 >> x;
        }
        mask[y] = 0xffff;
        pixels[y] = _byteswap_ushort(pixels[y]);
    }
    return CreateIcon(nullptr, 16, 16, 1, 1, reinterpret_cast<BYTE*>(mask), reinterpret_cast<BYTE*>(pixels));
}

void AddButtons(HWND hwnd) {
    ComPtr<ITaskbarList3> bar;
    if (FAILED(CoCreateInstance(CLSID_TaskbarList, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&bar))) ||
        FAILED(bar->HrInit())) return;
    THUMBBUTTON buttons[3]{};
    for (UINT i = 0; i < 3; ++i) {
        buttons[i].dwMask = THB_ICON | THB_TOOLTIP;
        buttons[i].iId = FirstButton + i;
        buttons[i].hIcon = MediaIcon(i);
        wcscpy_s(buttons[i].szTip, Labels[i]);
    }
    bar->ThumbBarAddButtons(hwnd, 3, buttons);
    for (auto& b : buttons) if (b.hIcon) DestroyIcon(b.hIcon);
}

LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR data) {
    static const UINT created = RegisterWindowMessageW(L"TaskbarButtonCreated");
    if (created && msg == created) AddButtons(hwnd);
    if (msg == WM_COMMAND && HIWORD(w) == THBN_CLICKED && LOWORD(w) >= FirstButton && LOWORD(w) < FirstButton + 3) {
        reinterpret_cast<Click>(data)(LOWORD(w) - FirstButton);
        return 0;
    }
    if (msg == WM_NCDESTROY) RemoveWindowSubclass(hwnd, WindowProc, id);
    return DefSubclassProc(hwnd, msg, w, l);
}

HRESULT AddTasks(ICustomDestinationList* list) {
    wchar_t exe[MAX_PATH];
    auto size = GetModuleFileNameW(nullptr, exe, MAX_PATH);
    if (!size || size >= MAX_PATH) return E_FAIL;
    ComPtr<IObjectCollection> tasks;
    if (FAILED(CoCreateInstance(CLSID_EnumerableObjectCollection, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&tasks)))) return E_FAIL;
    for (int i = 0; i < 3; ++i) {
        ComPtr<IShellLinkW> link;
        ComPtr<IPropertyStore> props;
        if (FAILED(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link))) ||
            FAILED(link->SetPath(exe)) || FAILED(link->SetArguments(Commands[i])) || FAILED(link.As(&props))) return E_FAIL;
        PROPVARIANT title{};
        if (FAILED(InitPropVariantFromString(Labels[i], &title))) return E_FAIL;
        auto hr = props->SetValue(PKEY_Title, title);
        PropVariantClear(&title);
        if (FAILED(hr) || FAILED(props->Commit()) || FAILED(tasks->AddObject(link.Get()))) return E_FAIL;
    }
    return list->AddUserTasks(tasks.Get());
}
}

extern "C" __declspec(dllexport) BOOL AttachPlayerControls(HWND hwnd, Click callback) {
    return callback && SetWindowSubclass(hwnd, WindowProc, FirstButton, reinterpret_cast<DWORD_PTR>(callback));
}

extern "C" __declspec(dllexport) BOOL PublishPlayerTasks() {
    ComPtr<ICustomDestinationList> list;
    if (FAILED(CoCreateInstance(CLSID_DestinationList, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&list)))) return FALSE;
    UINT count = 0;
    ComPtr<IObjectArray> removed;
    if (FAILED(list->BeginList(&count, IID_PPV_ARGS(&removed)))) return FALSE;
    if (FAILED(AddTasks(list.Get()))) { list->AbortList(); return FALSE; }
    return SUCCEEDED(list->CommitList());
}
