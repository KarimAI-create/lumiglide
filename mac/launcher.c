// Lumiglide for macOS: points the engine at the parts inside this app, then becomes the player.
// SPDX-License-Identifier: GPL-2.0-or-later
#include <limits.h>
#include <mach-o/dyld.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

static char *join(const char *a, const char *b) { char *s = NULL; if (asprintf(&s, "%s%s", a, b) < 0) exit(1); return s; }

// VapourSynth's config is TOML, so backslashes and quotes need escaping.
static void quoted(FILE *f, const char *s) { fputc('"', f); for (; *s; s++) { if (*s == '"' || *s == '\\') fputc('\\', f); fputc(*s, f); } fputc('"', f); }

int main(int argc, char **argv) {
    char raw[PATH_MAX], self[PATH_MAX]; uint32_t n = sizeof raw;
    if (_NSGetExecutablePath(raw, &n) || !realpath(raw, self)) return 1;
    *strrchr(self, '/') = 0;                                    // .../Contents/MacOS
    char *mpv = join(self, "/mpv");
    *strrchr(self, '/') = 0;                                    // .../Contents
    char *engine = join(self, "/Resources/engine");
    char *python = join(engine, "/python/bin/python3.13");
    char *pylib = join(engine, "/python/lib/libpython3.13.dylib");
    char *vsscript = join(engine, "/python/lib/python3.13/site-packages/vapoursynth/libvsscript.dylib");

    const char *home = getenv("HOME");
    char *data = join(home ? home : "", "/Library/Application Support/Lumiglide");
    char *vsdir = join(data, "/vapoursynth"), *later = join(data, "/resume");
    mkdir(data, 0755); mkdir(vsdir, 0755); mkdir(later, 0755);

    // Written at every start, because the app may have been moved.
    struct stat st; FILE *f = fopen(join(vsdir, "/vapoursynth.toml"), "w");
    if (f && !stat(python, &st)) { char t[32]; snprintf(t, sizeof t, "%lld", (long long)st.st_mtime); quoted(f, vsscript); fputs(" = [", f); quoted(f, python); fputc(',', f); quoted(f, pylib); fputc(',', f); quoted(f, t); fputs("]\n", f); }
    if (f) fclose(f);

    setenv("XDG_CONFIG_HOME", data, 1); setenv("VSSCRIPT_PATH", vsscript, 1); setenv("PYTHONDONTWRITEBYTECODE", "1", 1);
    setenv("LUMIGLIDE_ENGINE", engine, 1); setenv("LUMIGLIDE_DATA", data, 1); setenv("LUMIGLIDE_MPV", mpv, 1);
    unsetenv("PYTHONHOME"); unsetenv("PYTHONPATH"); unsetenv("MPV_HOME");

    const char *fixed[] = { mpv, "--no-config", "--idle=yes", "--force-window=yes", "--keep-open=yes", "--geometry=1240x760", "--hwdec=auto-copy-safe", "--vo=gpu-next,gpu",
        "--video-sync=display-resample", "--volume-max=130", "--sub-auto=fuzzy", "--autocreate-playlist=same", "--title=${?media-title:${media-title} - }Lumiglide",
        "--watch-later-options=start", "--save-position-on-quit", "--screenshot-dir=~/Pictures", "--ytdl-format=bv*[height<=?1080]+ba/b", "--script-opts-append=osc-seekbarstyle=knob",
        join("--script=", join(engine, "/lumiglide.lua")), join("--watch-later-dir=", later), join("--script-opts-append=ytdl_hook-ytdl_path=", join(engine, "/yt-dlp")) };
    int k = sizeof fixed / sizeof *fixed, j = 0; const char **a = calloc(k + argc + 1, sizeof *a);
    for (int i = 0; i < k; i++) a[j++] = fixed[i];
    for (int i = 1; i < argc; i++) if (strncmp(argv[i], "-psn", 4)) a[j++] = argv[i];
    execv(mpv, (char **)a);
    perror("Lumiglide could not start its engine"); return 1;
}
