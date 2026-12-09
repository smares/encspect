#!/usr/bin/env python3
"""Writes the inputs of one round of the DRC probe (docs/development.md, "WMA dynamic range gain"): the patched files, the list of files and configs.json for `wma-decode-probe wma-drc`.

    python3 make_wma_drc_plan.py <round> <fixtures/asf folder> <out folder>

Round 1 is the survey, round 2 the full sweep of stored values (a few stored values, every mode, several reference and target settings). Later rounds are read from plan_<round>.json next to this script when it exists. Standard library only."""
import json
import pathlib
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
A = "external-windows-wma10pro-cbr-stereo-44k-192"


def cfg(name, props, stage="input", keep=False):
    return {"name": name, "stage": stage, "props": props, "keepPcm": keep}


def configs_round1():
    out = [cfg("m0", {"WMADEC_DRCMODE": 0})]
    for mode in (1, 2):
        out.append(cfg(f"m{mode}-unset", {"WMADEC_DRCMODE": mode}))
        for scale, avg, peak in ((1, -12, -2), (10, -122, -23), (100, -1223, -232)):
            base = {"WMADEC_DRCMODE": mode, "WMADRC_AVGREF": avg, "WMADRC_PEAKREF": peak}
            out.append(cfg(f"m{mode}-s{scale}-ref", base))
            out.append(cfg(f"m{mode}-s{scale}-tgt=ref", {**base, "WMADRC_AVGTARGET": avg, "WMADRC_PEAKTARGET": peak}))
            out.append(cfg(f"m{mode}-s{scale}-tgt-low", {**base, "WMADRC_AVGTARGET": -20 * scale, "WMADRC_PEAKTARGET": -6 * scale}))
            out.append(cfg(f"m{mode}-s{scale}-tgt-peak-only", {**base, "WMADRC_PEAKTARGET": -6 * scale}))
        out.append(cfg(f"m{mode}-s100-ref-positive", {"WMADEC_DRCMODE": mode, "WMADRC_AVGREF": 1223, "WMADRC_PEAKREF": 232}))
    # The property set at other stages (before the input type, after the output type).
    for stage in ("created", "output"):
        out.append(cfg(f"m1-unset-at-{stage}", {"WMADEC_DRCMODE": 1}, stage))
        out.append(cfg(f"m1-s100-tgt=ref-at-{stage}", {"WMADEC_DRCMODE": 1, "WMADRC_AVGREF": -1223, "WMADRC_PEAKREF": -232, "WMADRC_AVGTARGET": -1223, "WMADRC_PEAKTARGET": -232}, stage))
    return out


def configs_round2():
    out = configs_round1()
    # Other reference pairs and target sweeps at the per-1/100-dB scale, in case the survey shows that scale.
    for mode in (1, 2):
        for tag, avg, peak in (("a", -2000, -500), ("b", -600, -100)):
            base = {"WMADEC_DRCMODE": mode, "WMADRC_AVGREF": avg, "WMADRC_PEAKREF": peak}
            out.append(cfg(f"m{mode}-r{tag}-ref", base))
            out.append(cfg(f"m{mode}-r{tag}-tgt=ref", {**base, "WMADRC_AVGTARGET": avg, "WMADRC_PEAKTARGET": peak}))
        ref = {"WMADEC_DRCMODE": mode, "WMADRC_AVGREF": -1223, "WMADRC_PEAKREF": -232}
        for peak in (-100, -500, -1000, -1500):
            out.append(cfg(f"m{mode}-s100-pt{-peak}", {**ref, "WMADRC_AVGTARGET": -1223, "WMADRC_PEAKTARGET": peak}))
        for avg in (-800, -1500, -2500):
            out.append(cfg(f"m{mode}-s100-at{-avg}", {**ref, "WMADRC_AVGTARGET": avg, "WMADRC_PEAKTARGET": -232}))
    return out


def inputs_round2():
    ks = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32, 48, 64, 80, 96, 112, 127, 128, 129, 144, 160, 176, 192, 208, 224, 240, 248, 254, 255]
    patched = {A: [f"k{k}={k}" for k in ks] + ["ramp=ramp:0,64,128,255", "step=step:0,128,33"],
               A.replace("-192", "-128"): ["k64=64", "k200=200"], "external-windows-wma10pro-vbr-stereo-44k-q10": ["k64=64", "k200=200"]}
    plain = [A, A + "-no-drc", A.replace("-192", "-128"), "external-windows-wma10pro-cbr-stereo-44k-256", "external-windows-wma10pro-vbr-stereo-44k-q10",
             "external-windows-wma10pro-vbr-stereo-44k-q98", "external-windows-wma10pro-cbr-stereo-44k-64", "external-windows-wma10pro-cbr-5.1-48k-384"]
    return patched, plain


def configs_round3():
    return [cfg("m0", {"WMADEC_DRCMODE": 0}), cfg("m1-unset", {"WMADEC_DRCMODE": 1}), cfg("m2-unset", {"WMADEC_DRCMODE": 2}),
            cfg("m1-s100-tgt=ref", {"WMADEC_DRCMODE": 1, "WMADRC_AVGREF": -1223, "WMADRC_PEAKREF": -232, "WMADRC_AVGTARGET": -1223, "WMADRC_PEAKTARGET": -232})]


def inputs_round3():
    # Quiet encoded files (peak about -34 dBFS), made on the runner by the workflow: frame lengths 2048 and 512.
    ks = [5, 10, 13, 16, 20, 24, 28, 30, 31, 32, 33, 36, 40, 48, 56, 62, 63, 64, 65, 72, 80, 88, 94, 95, 96, 97, 104, 112, 120, 126, 127]
    patched = {"quiet-fs2048": [f"k{k}={k}" for k in ks] + ["k128=128", "k192=192", "k240=240", "ramp=ramp:0,64,128,255", "step=step:0,127,33"],
               "quiet-fs512": [f"k{k}={k}" for k in (16, 31, 32, 64, 96, 127, 128, 192, 240)] + ["step=step:0,127,130"]}
    return patched, ["quiet-fs2048", "quiet-fs512"]


def inputs_round4():
    # Other frame lengths (the committed framesize files, loud: small gains only), a 5.1 file (decoded to 2 channels), and bursts over a quiet bed (encoded on the runner).
    loud = ["k4=4", "k128=128", "k192=192", "k224=224", "k240=240", "step=step:0,128,33"]
    patched = {"external-windows-wma10pro-cbr-stereo-44k-192-framesize512": ["k8=8", "k192=192", "step=step:0,128,100"],
               "external-windows-wma10pro-cbr-stereo-44k-192-framesize1024": loud,
               "external-windows-wma10pro-cbr-stereo-44k-192-framesize4096": loud,
               "external-windows-wma10pro-cbr-5.1-48k-384": ["k4=4", "k192=192", "k224=224", "step=step:0,128,33"],
               "bursts-fs2048": ["k8=8", "k12=12", "k20=20", "k128=128", "k192=192", "k224=224", "ramp=ramp:0,64,128,255", "step=step:0,127,33"]}
    plain = ["bursts-fs2048", "external-windows-wma10pro-cbr-5.1-48k-384", "external-windows-wma10pro-cbr-stereo-44k-192-framesize1024", "external-windows-wma10pro-cbr-stereo-44k-192-framesize4096"]
    return patched, plain


def inputs_round1():
    patched = {A: ["k1=1", "k16=16", "k64=64", "k128=128", "k192=192", "k255=255", "ramp=ramp:0,64,128,255", "step=step:0,128,33"]}
    plain = [A, A + "-no-drc", A.replace("-192", "-128"), "external-windows-wma10pro-cbr-stereo-44k-256", "external-windows-wma10pro-vbr-stereo-44k-q10",
             "external-windows-wma10pro-vbr-stereo-44k-q98", "external-windows-wma10pro-cbr-stereo-44k-64", "external-windows-wma10pro-cbr-5.1-48k-384"]
    return patched, plain


def main(argv):
    rnd, fixtures, out = argv[1], pathlib.Path(argv[2]), pathlib.Path(argv[3])
    out.mkdir(parents=True, exist_ok=True)
    extra = HERE / f"plan_{rnd}.json"
    if extra.exists():
        plan = json.loads(extra.read_text(encoding="utf-8"))
        configs, patched, plain = plan["configs"], plan["patched"], plan["plain"]
    elif rnd == "1":
        configs = configs_round1()
        patched, plain = inputs_round1()
    elif rnd == "2":
        configs = configs_round2()
        patched, plain = inputs_round2()
    elif rnd == "4":
        configs = configs_round1()
        patched, plain = inputs_round4()
    elif rnd == "3":
        configs = configs_round3()
        patched, plain = inputs_round3()
    else:
        print("unknown round")
        return 2
    files = []
    for stem in plain:
        files.append(str(fixtures / (stem + ".wma")))
    for stem, specs in patched.items():
        subprocess.run([sys.executable, str(HERE / "make_wma_pro_drc_patches.py"), str(fixtures / (stem + ".wma")), str(fixtures / (stem + ".report.json")), str(out / "inputs")] + specs, check=True)
        for spec in specs:
            files.append(str(out / "inputs" / (stem + "-drc-" + spec.partition("=")[0] + ".wma")))
    (out / "configs.json").write_text(json.dumps(configs, indent=1), encoding="utf-8", newline="\n")
    (out / "files.txt").write_text("\n".join(files) + "\n", encoding="utf-8", newline="\n")
    print(len(files), "files,", len(configs), "configs,", len(files) * len(configs), "decodes")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
