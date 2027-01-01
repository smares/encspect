"""Builds FAAC, the Freeware Advanced Audio Coder, for encoder-written fixtures: the releases 1.31.1, 1.40
and 1.50 (which write "libfaac <version>" into a fill element) and 2.0, 2.1 and 2.2 (which do not, and add
HE-AAC), each from its tag's commit in github.com/FreewareAdvancedAudio/faac (before it,
github.com/knik0/faac, which now redirects there; both serve the same commits of the releases up to 2.2, and 3.0 and 3.2 only the first).

The commit is the pin, as for fdk_tool.py and exhale_tool.py: git checks the whole tree against it, where a
tag archive's bytes (GitHub builds it on request) are not promised to stay the same. check_sources.py asks
both repositories whether each tag still names its commit; where neither serves it, the tree comes from a git
bundle in the private repository (downloads.fetch_commit).

- 1.31.1 builds with autotools (bootstrap, configure, make), 1.40 and later with meson (and ninja); the
  libraries are static, so the front end runs from wherever it is copied to.
- A 2.x front end writes the MP4 tool atom "FAAC <version> (<commit>)" with the abbreviated commit of
  `git describe --always --dirty`; the build pins its length to 7 (core.abbrev), which the repository
  would otherwise choose by its size. A build from a tarball, without .git, writes "FAAC <version>".
- 3.0 builds with meson like 1.40 and later, and its front ends link the libraries statically; its parametric stereo
  encoder (HE-AAC v2) is behind the build option -Dencoder-ps=true, off by default, and is the variant "3.0-ps".
  Its tool atom is "FAAC <version> (<tag>)" (git describe names the release's tag, not a commit) followed by the
  rate or mode, the sample rate, the cutoff and the profile, and then the settings that differ from the defaults.
- 3.2 builds like 3.0; its Extended HE-AAC encoder (USAC, mono and stereo, MP4 or raw only) is behind -Dencoder-usac=true, the variant "3.2-usac".
  Its releases 3.0.1 to 3.1.2 were built too and are not pinned: Encspect's reading of their files (codec, layouts, findings) is 3.0's.
- FAAC refuses to overwrite its output, and 1.x writes the current time into the MP4 movie header: regenerating
  an M4A fixture changes its bytes (the 2.x files are the same each time).
- 1.40 and 1.50 name their versions "1.40.0" and "1.50.0" (meson.build's project version), and write them
  into the stream as "libfaac 1.40.0" and "libfaac 1.50.0"; 1.31.1 writes "libfaac 1.31.1".

FAAC is under the GNU Lesser General Public License, version 2.1 or later, with the ISO MPEG-4 reference code's
license for the code it is based on; it is built for encoding this project's own test signals and not
redistributed. Needs git, gcc, autoconf, automake and libtool for 1.31.1, meson and ninja (pip install meson
ninja) for the others.
"""

import os
import pathlib
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import downloads  # noqa: E402

REPOSITORIES = ["https://github.com/FreewareAdvancedAudio/faac.git", "https://github.com/knik0/faac.git"]

# The releases the old repository, knik0/faac, does not serve: it stops at 2.2 (its refs/tags has no faac-3.0 or faac-3.2).
ONLY_IN_FIRST_REPOSITORY = {"faac-3.0", "faac-3.2"}


def repositories(tag):
    """The repositories that serve a release's tag."""
    return REPOSITORIES[:1] if tag in ONLY_IN_FIRST_REPOSITORY else REPOSITORIES


# version: (tag, commit, build system, what the front end prints first, then the version)
RELEASES = {
    "1.31.1": ("faac-1.31.1", "3aec0c1cef9442fe2f8eb86a5b475c68e94f3306", "autotools", "FAAC 1.31.1"),
    "1.40": ("faac-1.40", "c899ee44ac1a0ca96c816e6c4d3de5a722d1cf56", "meson", "FAAC 1.40.0"),
    "1.50": ("faac-1.50", "79329efee51c9d3545bc4c7179b43a23fe350b6b", "meson", "FAAC 1.50.0"),
    "2.0": ("faac-2.0", "19504462aef3d444aa09b9cfcad0e2146889fb3b", "meson", "FAAC 2.0.0"),
    "2.1": ("faac-2.1", "028707109fe62da278870138e152ac664f9c6a4f", "meson", "FAAC 2.1.0"),
    "2.2": ("faac-2.2", "6acbe23ac9318d8f731ef38e0a56365f70af4797", "meson", "FAAC 2.2.0 (6acbe23)"),
    "3.0": ("faac-3.0", "63f5a05b590b958e263be5a6998de7b8dcfda100", "meson", "FAAC 3.0.0 (faac-3.0)"),
    "3.2": ("faac-3.2", "506464b6880421cbe20b72b7784b2fd451ab117f", "meson", "FAAC 3.2.0 (faac-3.2)"),
}

# The SHA-256 of each release's copy in the private repository, a git bundle of the tag and its commit.
BUNDLES = {
    "1.31.1": "a589feea20d00fabd6a73f32136398d6dd915110a8b65648ca85bfd897b79b97",
    "1.40": "c79b5ea42d16377f57ee6838f7208061157fa83751b575c5ff19a89bf37d3d43",
    "1.50": "bb787d22666c610972fa4af992ec7d08d1d5484a295788976478e0ec466d11d3",
    "2.0": "cd45d7106a498b0231b2385b9367d1e900b2ba59693e923bb4ad7a48b5fa5b43",
    "2.1": "06ff2769473d4991a72e5ef8c9b08e7fc08ee69e2aa39bb1e53d5fe0aa844ba4",
    "2.2": "641604e3b487ae99423609adc3fed61fbd56a6378adaf03d3154d45f7a5242b1",
    "3.0": "0c08d46a397f0ddc731a01300ddb5d626f9cf479bf3f99e5982a5b5d080c520d",
    "3.2": "f5873edb6d4b8e297e15c443c61682b359c03c4d16dc3e9fadaff00c6983ce65",
}

# Builds of a release with other meson options, named "<version>-<variant>": 3.0 builds its parametric stereo encoder
# (HE-AAC v2) only with -Dencoder-ps=true, off by default (the release notes: the patents have not expired), and 3.2 its
# Extended HE-AAC encoder only with -Dencoder-usac=true, also off by default.
VARIANTS = {"3.0-ps": ("3.0", ["-Dencoder-ps=true"]), "3.2-usac": ("3.2", ["-Dencoder-usac=true"])}


def pin(release):
    tag, commit, _, _ = RELEASES[release]
    return downloads.pin("encoders", tag, repositories(tag), commit, BUNDLES[release], tag)


def pins():
    return [pin(release) for release in RELEASES]


def tag_problems(only=None):
    """For check_sources.py: the repositories that do not serve a tag with its pinned commit; only, if given,
    is a set of (tag, repository) to check."""
    problems = []
    for tag, commit, _, _ in RELEASES.values():
        for repository in repositories(tag):
            if only is not None and (tag, repository) not in only:
                continue
            result = subprocess.run(["git", "ls-remote", repository, f"refs/tags/{tag}", f"refs/tags/{tag}^{{}}"], capture_output=True, text=True)
            if result.returncode != 0:
                problems.append(f"{repository} {tag}: {result.stderr.strip().splitlines()[-1] if result.stderr.strip() else f'git exit {result.returncode}'}")
                continue
            # An annotated tag lists itself and, with ^{}, its commit; a lightweight tag lists its commit.
            named = [line.split()[0] for line in result.stdout.splitlines()]
            if not named or named[-1] != commit:
                problems.append(f"{repository} {tag}: names {named[-1] if named else 'nothing'}, expected {commit}")
    return problems


def build(version):
    """Builds FAAC `version` in a new temporary directory and returns the front end, a copy that depends on
    nothing else in it: the directory is the binary's parent, to remove when done."""
    release, options = VARIANTS.get(version, (version, []))
    tag, commit, system, banner = RELEASES[release]
    root = pathlib.Path(tempfile.mkdtemp(prefix=f"faac-{version}-"))
    source = root / "src"
    pin(release).fetch(source)
    if system == "autotools":
        subprocess.run(["./bootstrap"], cwd=source, check=True, capture_output=True)
        subprocess.run(["./configure", "--disable-shared"], cwd=source, check=True, capture_output=True)
        subprocess.run(["make", "-j4"], cwd=source, check=True, capture_output=True)
        built = source / "frontend" / "faac"
    else:
        environment = dict(os.environ, GIT_CONFIG_COUNT="1", GIT_CONFIG_KEY_0="core.abbrev", GIT_CONFIG_VALUE_0="7")
        build_directory = root / "build"
        subprocess.run(["meson", "setup", str(build_directory), str(source), "-Ddefault_library=static", "--buildtype=release", *options], check=True,
                       capture_output=True, env=environment)
        subprocess.run(["ninja", "-C", str(build_directory)], check=True, capture_output=True, env=environment)
        built = build_directory / "frontend" / "faac"
    binary = root / "faac"
    shutil.copy2(built, binary)
    if (built.parent / "faam").exists():
        # 3.0's MP4 muxer and tag editor, which writes the chapters the faac front end does not
        shutil.copy2(built.parent / "faam", root / "faam")
    shutil.rmtree(source, ignore_errors=True)
    shutil.rmtree(root / "build", ignore_errors=True)
    result = subprocess.run([str(binary), "-h"], capture_output=True, text=True)
    if banner not in result.stdout + result.stderr:
        raise SystemExit(f"{binary} is not {banner}")
    return binary
