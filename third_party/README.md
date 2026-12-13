# Third-party sources

Tools the fixture scripts build to cross-check the analyzer. They are committed rather than downloaded or installed, so the checks keep working when the original downloads disappear. The analyzer does not use them.

| Directory | What | Origin | License |
|---|---|---|---|
| `minimp3` | `minimp3.h`, a single-header MP3 decoder by lieff | [lieff/minimp3](https://github.com/lieff/minimp3) at commit `ea99364f61c14656440e8d77e9c233ccf3124633`, SHA-256 `57e437c5c1f0e8b243885d3929c8973b5e6c778451e0100ab4251d19915cb3ad` | CC0 1.0 (`minimp3/LICENSE`) |
| `getid3` | getID3 by James Heinrich: `getid3.php`, `getid3.lib.php`, `module.audio.mp3.php` and the ID3v1, ID3v2, APE and Lyrics3 tag modules, unchanged | [JamesHeinrich/getID3](https://github.com/JamesHeinrich/getID3) at commit `9ee5678f1cfb68f6ccc9efc08511c61cbdb78b5a` | Used under the LGPL 3.0, one of the licenses it offers (`getid3/license.txt`, `getid3/licenses/`) |
| `encspot` | EncSpot Console 2.01 by GuerillaSoft, as ported to Linux by Francis Russell (CMake build, buffer overflow fixes, the scalefactor regression fix of 2011-03-07), unchanged | `encspot-2.01+mtn20110729.tar.bz2` from [unchartedbackwaters.co.uk](https://www.unchartedbackwaters.co.uk/pyblosxom/static/encspot) (`https://www.unchartedbackwaters.co.uk/files/encspot/encspot-2.01+mtn20110729.tar.bz2`), SHA-256 `6b1be223393f94b5646f26c9da34c8b6addc2b0c64244b7e976a22b43a252014`. `debian/` is the port's own packaging, with its copyright file. | BSD 3-clause ("New BSD", `encspot/LICENSE`) |
| `mp3guessenc` | mp3guessenc 0.27.6 beta by Elio Blanca and others | The Ubuntu and Debian source package `0.27.6~beta+dfsg-1`: `mp3guessenc_0.27.6~beta+dfsg.orig.tar.gz` (SHA-256 `e6da8a7b629dcacdf9770592bacf3017e6aece68a3cca60d887bcde3d7b786a4`) with the patches of `mp3guessenc_0.27.6~beta+dfsg-1.debian.tar.xz` (SHA-256 `3056e3b7bdb7bd2dea934d6f5229a36b514b644b2a8dbcab3ac2c4ad141cf43a`) applied, which only change the Makefile and drop the build date from `-V`. `debian/` keeps those patches and Debian's copyright file. | LGPL 2.1 or later (`mp3guessenc/COPYING`) |

`scripts/fixtures/minimp3_tool.py`, `scripts/fixtures/guessenc_tool.py` and `scripts/fixtures/encspot_tool.py` build them; `scripts/fixtures/getid3_tool.py` runs getID3 with PHP. Change nothing in these directories except to update a tool, and then update this table.

The MP4 and AAC fixture scripts build three more encoders from their repositories at pinned commits rather than from committed sources, since they only regenerate committed fixtures and CI does not need them: the Fraunhofer FDK AAC library 2.0.2 ([mstorsjo/fdk-aac](https://github.com/mstorsjo/fdk-aac) at `801f67f671929311e0c9952c5f92d6e147c7b003`, Fraunhofer FDK AAC Codec Library license), the fdkaac 1.0.0 front end ([nu774/fdkaac](https://github.com/nu774/fdkaac) at `f2f9c1b4bbc0c6c579dc79a2ce5277d2dc505551`, zlib-style license; one line added to let it signal SBR hierarchically) and exhale 1.2.2 ([ecodis/exhale](https://gitlab.com/ecodis/exhale) at `8cddccddec9d44b156fc7390a926e87691ce2668`, exhale Copyright License), in `scripts/fixtures/fdk_tool.py` and `scripts/fixtures/exhale_tool.py`. Nothing they build is redistributed but the fixtures they encode.

# GUI dependencies

The GUI (`src/Encspect.Gui`) uses Avalonia from NuGet, at the exact versions in `Directory.Packages.props`. Every package it brings in is free and open source. The file list uses wieslawsoltes/TreeDataGrid, an MIT package of its own, not Avalonia's TreeDataGrid, which moved to a commercial license. The only native libraries the project ships are the ones Avalonia needs (see the plan's non-goals): Skia and HarfBuzz, which it draws and shapes text with, on every platform; ANGLE (`av_libglesv2.dll`), through which it draws with Direct3D, on Windows; and Avalonia.Native (`libAvaloniaNative.dylib`), its macOS backend. Linux builds have no other: the Wayland and X11 backends are managed code over the system's own libraries. The GUI's `--self-check` loads each of them.

| Package | Version | What | License |
|---|---|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent | 12.2.1 | The UI framework, its desktop platforms and the Fluent theme | MIT |
| Avalonia.Wayland, NWayland | 12.2.1, 0.11.0 | The experimental native Wayland backend, opt-in, and its protocol bindings (managed code only) | MIT |
| TreeDataGrid, TreeDataGrid.Core | 12.2.0 | The file list (wieslawsoltes/TreeDataGrid; the packages carry no license file, see THIRD-PARTY-NOTICES.md) | MIT |
| System.Reactive | 5.0.0 | Reactive extensions, which TreeDataGrid requires (managed code only) | MIT |
| Avalonia.Native, Avalonia.Win32, Avalonia.X11, Avalonia.FreeDesktop, Avalonia.FreeDesktop.AtSpi, Avalonia.Skia, Avalonia.HarfBuzz, Avalonia.Remote.Protocol | 12.2.1 | Platform backends, drawing and text shaping (pulled in by Avalonia.Desktop) | MIT |
| Avalonia.BuildServices | 12.0.0 | Avalonia's build-time usage telemetry; it runs during builds only, not in the app, and `AVALONIA_TELEMETRY_OPTOUT=1` turns it off | MIT |
| Avalonia.Angle.Windows.Natives | 2.1.27548.20260419 | ANGLE, OpenGL on Direct3D for Windows | BSD 3-Clause |
| SkiaSharp and SkiaSharp.NativeAssets.* | 3.119.4 | Skia, the 2D graphics library | MIT (Skia itself BSD 3-Clause) |
| HarfBuzzSharp and HarfBuzzSharp.NativeAssets.* | 8.3.1.3 | HarfBuzz, text shaping | MIT (HarfBuzz itself Old MIT) |
| MicroCom.Runtime | 0.11.7 | COM-style interop for the macOS backend | MIT |
| Tmds.DBus.Protocol | 0.94.1 | D-Bus for the Linux backend | MIT |

The GUI tests (`tests/Encspect.Gui.Tests`) add Avalonia.Headless.XUnit, Avalonia.Headless and Avalonia.Fonts.Inter 12.2.1 (MIT), and xUnit v3 3.2.2 with its packages (Apache 2.0), which the headless test support requires; the other tests stay on xUnit 2. None of these ship with the GUI.
