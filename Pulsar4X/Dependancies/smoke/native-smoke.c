/*
 * Native smoke test for the Pulsar4X client libraries.
 *
 *   native-smoke <directory-with-the-natives> <win|linux|osx>
 *
 * Loads SDL3, SDL3_image, SDL3_ttf and cimgui from that directory (full
 * paths, the way the .NET host does, so their dependencies must be found
 * next to them) and prints:
 *
 *   SDL_GetVersion, SDL_GetRevision, IMG_Version, TTF_Version,
 *   TTF_GetFreeTypeVersion, TTF_GetHarfBuzzVersion, igGetVersion
 *
 * Exit code 0 only when every library loaded and every call returned.
 * No window or video driver is opened. One C file for Windows (LoadLibrary),
 * Linux and macOS (dlopen) so the same test runs in every CI job and under
 * Wine. Build: see Pulsar4X/docs/native-deps.md.
 */
#ifndef _WIN32
#ifndef _GNU_SOURCE
#define _GNU_SOURCE
#endif
#endif
#include <stdio.h>
#include <stdlib.h>
#include <stdint.h>
#include <string.h>

#ifdef _WIN32
#include <windows.h>
typedef HMODULE lib_t;
static lib_t open_lib(const char *path) {
    return LoadLibraryExA(path, NULL, LOAD_WITH_ALTERED_SEARCH_PATH);
}
static void *sym(lib_t l, const char *n) { return (void *)GetProcAddress(l, n); }
static void last_error(char *buf, size_t n) {
    snprintf(buf, n, "GetLastError=%lu", (unsigned long)GetLastError());
}
#else
#include <dlfcn.h>
#ifdef __APPLE__
#include <mach-o/dyld.h>
#else
#include <link.h>
#endif
typedef void *lib_t;
static lib_t open_lib(const char *path) { return dlopen(path, RTLD_NOW | RTLD_LOCAL); }
static void *sym(lib_t l, const char *n) { return dlsym(l, n); }
static void last_error(char *buf, size_t n) {
    const char *e = dlerror();
    snprintf(buf, n, "%s", e ? e : "unknown");
}
#endif

static int failures = 0;

/* A 3x2 RGBA PNG, decoded through SDL3_image to prove an image backend works. */
static const unsigned char test_png[] = {
    0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0x00, 0x00, 0x00, 0x0d, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00, 0x02, 0x08, 0x06, 0x00, 0x00, 0x00, 0x9d, 0x74, 0x66, 0x1a, 0x00, 0x00, 0x00, 0x14, 0x49, 0x44, 0x41, 0x54, 0x78, 0xda, 0x63, 0xf8, 0xcf, 0xc0, 0xf0, 0x1f, 0x0c, 0x19, 0xfe, 0x43, 0x48, 0x18, 0x07, 0x00, 0x95, 0x84, 0x0b, 0xf5, 0x37, 0x93, 0xa1, 0xf3, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4e, 0x44, 0xae, 0x42, 0x60, 0x82
};

#ifndef _WIN32
/* Count loaded images that are SDL3 itself (libSDL3.so*, libSDL3.dylib,
 * libSDL3.0.dylib; not SDL3_image or SDL3_ttf). More than one means image
 * or ttf pulled in a second copy of SDL, whose state would not be shared. */
static int sdl_images = 0;
static void count_sdl_name(const char *path) {
    const char *base = path ? strrchr(path, '/') : NULL;
    base = base ? base + 1 : path;
    if (base && (!strncmp(base, "libSDL3.so", 10) || !strncmp(base, "libSDL3.dylib", 13) ||
                 !strncmp(base, "libSDL3.0.dylib", 15)))
        sdl_images++;
}
#ifdef __APPLE__
static int count_sdl_images(void) {
    uint32_t i, n = _dyld_image_count();
    sdl_images = 0;
    for (i = 0; i < n; i++) count_sdl_name(_dyld_get_image_name(i));
    return sdl_images;
}
#else
static int phdr_cb(struct dl_phdr_info *info, size_t size, void *data) {
    (void)size; (void)data;
    count_sdl_name(info->dlpi_name);
    return 0;
}
static int count_sdl_images(void) {
    sdl_images = 0;
    dl_iterate_phdr(phdr_cb, NULL);
    return sdl_images;
}
#endif
#endif

static lib_t load(const char *dir, const char *file) {
    char path[4096];
    char err[1024];
    snprintf(path, sizeof path, "%s/%s", dir, file);
    lib_t l = open_lib(path);
    if (!l) {
        last_error(err, sizeof err);
        printf("FAIL load %s: %s\n", path, err);
        failures++;
    } else {
        printf("ok   load %s\n", file);
    }
    return l;
}

static void *need(lib_t l, const char *name) {
    void *p = l ? sym(l, name) : NULL;
    if (!p) {
        printf("FAIL symbol %s\n", name);
        failures++;
    }
    return p;
}

int main(int argc, char **argv) {
    const char *dir, *plat;
    const char *sdl, *img, *ttf, *cim;
    lib_t lsdl, limg, lttf, lcim;

    if (argc != 3) {
        fprintf(stderr, "usage: %s <native-dir> <win|linux|osx>\n", argv[0]);
        return 2;
    }
    dir = argv[1];
    plat = argv[2];
    if (!strcmp(plat, "win")) {
        sdl = "SDL3.dll"; img = "SDL3_image.dll"; ttf = "SDL3_ttf.dll"; cim = "cimgui.dll";
    } else if (!strcmp(plat, "osx")) {
        sdl = "libSDL3.dylib"; img = "libSDL3_image.dylib"; ttf = "libSDL3_ttf.dylib"; cim = "cimgui.dylib";
    } else {
        sdl = "libSDL3.so"; img = "libSDL3_image.so"; ttf = "libSDL3_ttf.so"; cim = "cimgui.so";
    }

    lsdl = load(dir, sdl);
    limg = load(dir, img);
    lttf = load(dir, ttf);
    lcim = load(dir, cim);

    {
        int (*get_version)(void) = need(lsdl, "SDL_GetVersion");
        const char *(*get_revision)(void) = need(lsdl, "SDL_GetRevision");
        if (get_version) {
            int v = get_version();
            printf("SDL_GetVersion=%d (%d.%d.%d)\n", v, v / 1000000, (v / 1000) % 1000, v % 1000);
        }
        if (get_revision) printf("SDL_GetRevision=%s\n", get_revision());
    }
    {
        int (*f)(void) = need(limg, "IMG_Version");
        if (f) { int v = f(); printf("IMG_Version=%d (%d.%d.%d)\n", v, v / 1000000, (v / 1000) % 1000, v % 1000); }
    }
    {
        int (*f)(void) = need(lttf, "TTF_Version");
        int (*init)(void) = need(lttf, "TTF_Init");
        void (*ft)(int *, int *, int *) = need(lttf, "TTF_GetFreeTypeVersion");
        void (*hb)(int *, int *, int *) = need(lttf, "TTF_GetHarfBuzzVersion");
        if (init && !init()) { printf("FAIL TTF_Init\n"); failures++; }
        if (f) { int v = f(); printf("TTF_Version=%d (%d.%d.%d)\n", v, v / 1000000, (v / 1000) % 1000, v % 1000); }
        if (ft) { int a = 0, b = 0, c = 0; ft(&a, &b, &c); printf("TTF_GetFreeTypeVersion=%d.%d.%d\n", a, b, c); }
        if (hb) { int a = 0, b = 0, c = 0; hb(&a, &b, &c); printf("TTF_GetHarfBuzzVersion=%d.%d.%d\n", a, b, c); }
    }
    {
        /* Decode the embedded PNG: SDL_IOFromConstMem + IMG_Load_IO. No video needed. */
        void *(*io_from_mem)(const void *, size_t) = need(lsdl, "SDL_IOFromConstMem");
        void *(*img_load_io)(void *, int) = need(limg, "IMG_Load_IO");
        void (*destroy)(void *) = need(lsdl, "SDL_DestroySurface");
        if (io_from_mem && img_load_io && destroy) {
            void *surf = img_load_io(io_from_mem(test_png, sizeof test_png), 1);
            if (!surf) {
                printf("FAIL IMG_Load_IO could not decode the test PNG\n");
                failures++;
            } else {
                /* SDL_Surface starts: Uint32 flags; int format; int w; int h; */
                const int *f = (const int *)surf;
                printf("IMG_Load_IO PNG decoded: %dx%d\n", f[2], f[3]);
                if (f[2] != 3 || f[3] != 2) { printf("FAIL unexpected PNG size\n"); failures++; }
                destroy(surf);
            }
        }
    }
    {
        const char *(*f)(void) = need(lcim, "igGetVersion");
        if (f) printf("igGetVersion=%s\n", f());
    }

#ifndef _WIN32
    {
        int n = count_sdl_images();
        printf("loaded SDL3 images=%d\n", n);
        if (n != 1) { printf("FAIL expected exactly one SDL3 image\n"); failures++; }
    }
#endif
    if (failures) {
        printf("SMOKE FAILED (%d problem%s)\n", failures, failures == 1 ? "" : "s");
        return 1;
    }
    printf("SMOKE OK\n");
    return 0;
}
