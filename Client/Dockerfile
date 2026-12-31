# The Linux client's build tools, and nothing else: the sources are mounted, not copied.
#   docker compose run --rm client-build      ->  build/linux/TClient      (from the repo root)
# Debian 12: clang 19, and a glibc (2.36) old enough for the binary to run on most distributions.
FROM debian:bookworm-slim

# The rm: what the packages pull in but a compiler never opens (Mesa's drivers and their LLVM 15,
# libclang, the sanitizers).
# X11, Wayland and OpenGL: the headers SDL3 and bgfx need. Audio is loaded at run time (miniaudio).
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
        clang-19 lld-19 libc++-19-dev libc++abi-19-dev cmake ninja-build zlib1g-dev pkg-config rsync \
        libx11-dev libxext-dev libxrandr-dev libxcursor-dev libxi-dev libxfixes-dev \
        libxkbcommon-dev libwayland-dev libegl-dev libgl-dev \
 && cd /usr/lib/x86_64-linux-gnu \
 && rm -rf dri libLLVM-15* libclang-19.so* libasan.so* libtsan.so* libubsan.so* \
 && rm -rf /usr/lib/llvm-19/lib/LLVMPolly.so /usr/lib/gcc/x86_64-linux-gnu/12/lib?san* \
 && rm -rf /var/lib/apt/lists/* /var/cache/* /var/log/* /usr/share/doc /usr/share/man /usr/share/locale /usr/share/cmake-*/Help \
 && clang++-19 --version && ld.lld-19 --version && cmake --version

# The sources are synced to a volume and built there: a Windows or macOS mount is far too slow for
# CMake, and the next build is incremental. Only TClient and its Fonts are written back.
ENV LLVM=19 HOME=/cache OUT=/src/build/linux
VOLUME /cache
CMD mkdir -p /cache/src \
 && rsync -a --delete --exclude="/Lib/3rdParty/DirectX9*" --exclude=/Lib/3rdParty/HShield --exclude=/Lib/3rdParty/zlib \
        /src/Client /src/Lib /cache/src/ \
 && exec bash /cache/src/Client/build-linux.sh
