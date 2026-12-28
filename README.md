# Lumiglide

A free, open-source video player that makes video play at 60 or 120 fps in real time. For Windows and Mac.

Most films and shows have 24 to 30 frames a second. Lumiglide works out how things move between those frames and draws new ones, so motion looks smooth.

![Lumiglide on Windows](docs/windows.png)

## Download

Get the newest version from [Releases](../../releases/latest).

| System | File |
|---|---|
| Windows 10 or 11, 64-bit | `Lumiglide-Windows-Setup.exe`, or `Lumiglide-Windows-Portable.zip` to run without installing |
| Mac with Apple Silicon, macOS 15 or later | `Lumiglide-Mac-Apple-Silicon.dmg` |
| Mac with Intel, macOS 15 or later | `Lumiglide-Mac-Intel.dmg` |

The apps are not signed with a paid certificate, so your system warns you the first time:

- **Windows:** choose *More info*, then *Run anyway*.
- **Mac:** open it once, then go to *System Settings > Privacy & Security* and choose *Open Anyway*.

## Features

- 60 fps, 120 fps, your screen's own rate, or double the original
- Automatic quality that adjusts to what your computer can keep up with
- Optional AI mode (RIFE) for strong graphics cards
- Artifact hiding, scene cut handling, and tuning for animation
- Side-by-side comparison with the original
- Black bar removal and a soft glow around the picture
- Web links, subtitles, several audio tracks, playback speed, and resume
- Save a smooth copy of a video as a new file

## Keys

| Key | Action |
|---|---|
| Space | Play or pause |
| F | Full screen |
| Left, Right | Back or forward 5 seconds |
| I | Smooth motion on or off |
| C | Compare with the original |
| P | Settings panel |
| S | Screenshot |

## Limits

- Copy-protected streams such as Netflix cannot be played.
- AI mode is very heavy. If it is too slow, Lumiglide switches to normal smoothing.
- The Mac version is tested on GitHub's Mac machines, not yet on many real Macs. Please [report problems](../../issues).

## Build it yourself

Windows needs [Inno Setup 6](https://jrsoftware.org/isinfo.php). Mac needs Xcode's command line tools. Both scripts download fixed versions of the parts below and check their hashes.

```
powershell -ExecutionPolicy Bypass -File windows/package.ps1
bash mac/build.sh
```

## How it works

[mpv](https://mpv.io) plays the video. [VapourSynth](https://www.vapoursynth.com) runs [`engine/smooth.vpy`](engine/smooth.vpy), which makes the new frames with [MVTools](https://github.com/dubhater/vapoursynth-mvtools) or [RIFE](https://github.com/styler00dollar/VapourSynth-RIFE-ncnn-Vulkan). [yt-dlp](https://github.com/yt-dlp/yt-dlp) opens web links. Thanks to everyone who makes these.

## Licence

Lumiglide is free under the [GNU GPL, version 2 or later](LICENSE). Bundled parts keep their own licences, listed in [licenses](licenses/THIRD-PARTY.txt). It is an independent project, not connected with any other motion-smoothing product.
