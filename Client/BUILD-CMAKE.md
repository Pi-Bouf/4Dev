# Building the client with CMake

`Client/CMakeLists.txt` builds the client and its libraries (TClient, Engine Lib, TChart, TCML,
TComp, HwidLib), **64-bit only**, for Windows and Linux. For Linux, see `Dockerfile` (`docker compose
run --rm client-build` from the repo root) or `build-linux.sh`. The rest of this page is about Windows.

## Requirements

Visual Studio 2026 (or its Build Tools) with:
- Desktop development with C++, x86/x64 tools and the Windows 11 SDK (10.0.26100)
- C++ Clang Compiler for Windows

The repo-root `.vsconfig` lists exactly these components: in the Visual Studio Installer, use
*More > Import configuration* and pick it (Visual Studio also offers to install them when it opens
the repo). MFC and ATL are not needed: only `Tools/Happy` and the old C++ servers still use them.

CMake and Ninja come with Visual Studio. Everything else (DirectX 9 SDK, zlib, HShield) is in
`Lib/3rdParty`.

## Build

```powershell
.\Client\build.ps1                    # clang-cl -> build\clang-x64\bin\TClient.exe
.\Client\build.ps1 -Deploy            # also copies TClient.exe into Game\
.\Client\build.ps1 -Clean             # from scratch
.\Client\build.ps1 -Preset msvc-x64   # MSVC -> build\msvc-x64\bin\TClient.exe
.\Client\build.ps1 -Target TCMLParser # the UI script compiler -> build\clang-x64\bin\TCMLParser.exe
```

`TCMLParser` (`Tools/TCMLParser`) turns UI scripts (`.tsc`) into `Game/TClientCmd.tif` and back. Without
arguments it opens its window; `TCMLParser.cpp` lists the command lines.

`build.ps1` enters the x64 developer environment itself. From an existing x64 developer prompt:

```powershell
cd Client
cmake --preset clang-x64
cmake --build --preset clang-x64
```

## clang-cl

Needs the *C++ Clang Compiler for Windows* component (in `.vsconfig`). clang is the compiler of
the Linux/macOS port, so keep this preset building. What it requires from the code:

- No `&Type(...)` on temporaries: use `TTEMP(Type(...))` (T3D.h), valid until the end of the
  full expression like before.
- No `CString` passed to `...` (Format, printf, CTChart::Format): cast it, `(LPCTSTR)str`. With
  clang the call would abort at runtime.
- No non-ASCII narrow string literals that reach the game: clang only has a UTF-8 execution
  charset, so write CP949 bytes as `\x` escapes (TRACE/ASSERT texts and comments may stay).
- No temporaries bound to non-const references, no narrowing in `{...}` initializers,
  `&Class::Method` in message maps, no `struct X()` constructors.

## Notes

- The old DirectX SDK include folder must come after the Windows SDK one (its dxgi headers are
  older). `cmake/TClientCommon.cmake` handles that.
- Do not add `/Gy-`: `/O2` implies `/Gy`, which `/OPT:REF` needs to drop unused functions
  (without it the exe grows by about 490 KB).
- Source files are listed explicitly in each `CMakeLists.txt`: add new files there.
