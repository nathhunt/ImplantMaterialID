"""
Renders the UI images in docs/images/ used by the README.

They are HTML mock-ups of Views/MainWindow.xaml, not screenshots of the real WPF app (which only
runs on Windows with ESAPI), so fonts and control styling differ slightly. The numbers on them
are real: the cutoff tables are read from Models/PercentileReferenceData.cs and classified with
a port of Models/ImplantMaterialClassifier.cs. Re-run after changing the window or the classifier.

Needs Pillow and a Chromium/Chrome binary:

    python docs/render_ui_images.py --chrome /path/to/chrome

(--chrome defaults to $CHROME, then chromium / google-chrome on PATH.)
"""

import argparse
import html
import math
import os
import re
import shutil
import subprocess
import tempfile

from PIL import Image, ImageChops

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
REFERENCE_CS = os.path.join(ROOT, "ImplantMaterialID", "Models", "PercentileReferenceData.cs")
CLASSIFIER_CS = os.path.join(ROOT, "ImplantMaterialID", "Models", "ImplantMaterialClassifier.cs")
OUT_DIR = os.path.join(ROOT, "docs", "images")


# --- Reference data and classifier (port of the C#) ---------------------------------------

def _read(path):
    with open(path, encoding="utf-8") as f:
        return f.read()


def _array(src, name):
    m = re.search(name + r"\s*=\s*\{([^}]*)\}", src)
    return [float(v) for v in m.group(1).split(",")]


def _table(src, name):
    m = re.search(name + r"\s*=\s*\{(.*?)\};", src, re.S)
    return [[float(v) for v in row.split(",")] for row in re.findall(r"\{([^{}]*)\}", m.group(1))]


def _const(src, name):
    return float(re.search(r"const \w+ " + name + r"\s*=\s*([0-9.]+)", src).group(1))


REF = _read(REFERENCE_CS)
CLS = _read(CLASSIFIER_CS)
DIAMETERS = _array(REF, "DiametersMm")
PIXELS = _array(REF, "PixelSizesMm")
CUTOFF = _table(REF, "CutoffHu")
LOWEST_TI = _table(REF, "LowestTitaniumHu")
HIGHEST_SS = _table(REF, "HighestStainlessSteelHu")
GREY = _const(CLS, "GreyZoneFraction")
TOLERANCE = _const(CLS, "OutsideRangeTolerance")
LOW_VOXELS = _const(CLS, "LowVoxelCountWarning")


def _bracket(axis, v):
    if v <= axis[0]:
        return 0, 0, 0.0, v < axis[0]
    if v >= axis[-1]:
        return len(axis) - 1, len(axis) - 1, 0.0, v > axis[-1]
    for i in range(len(axis) - 1):
        if axis[i] <= v <= axis[i + 1]:
            return i, i + 1, (v - axis[i]) / (axis[i + 1] - axis[i]), False


def _lookup(table, d, px):
    i0, i1, t, dc = _bracket(DIAMETERS, d)
    j0, j1, u, pc = _bracket(PIXELS, px)
    lg = lambda i, j: math.log(table[i][j])
    v = ((1 - t) * (1 - u) * lg(i0, j0) + t * (1 - u) * lg(i1, j0)
         + (1 - t) * u * lg(i0, j1) + t * u * lg(i1, j1))
    return math.exp(v), dc, pc


def classify(p80, p90, voxels, d, px):
    metric = (p80 + p90) / 2
    cutoff, dc, pc = _lookup(CUTOFF, d, px)
    lo_ti = _lookup(LOWEST_TI, d, px)[0]
    hi_ss = _lookup(HIGHEST_SS, d, px)[0]
    lower, upper = lo_ti * (1 - TOLERANCE), hi_ss * (1 + TOLERANCE)
    outside = metric < lower or metric > upper
    in_grey = cutoff * (1 - GREY) < metric < cutoff * (1 + GREY)
    side = "Stainless steel" if metric > cutoff else "Titanium"
    warnings = []
    if metric < lower:
        warnings.append(f"The HU ({metric:.0f}) is well below the lowest value measured for titanium at this "
                        f"diameter and pixel size ({lo_ti:.0f} HU). The contour may include material that is "
                        "not part of the implant.")
    elif metric > upper:
        warnings.append(f"The HU ({metric:.0f}) is well above the highest value measured for stainless steel at "
                        f"this diameter and pixel size ({hi_ss:.0f} HU). The implant may be a denser metal "
                        "(e.g. cobalt-chrome).")
    elif in_grey:
        warnings.append(f"The HU ({metric:.0f}) is within {GREY:.0%} of the boundary between the two metals for "
                        f"this diameter and pixel size ({cutoff:.0f} HU).")
    if voxels < LOW_VOXELS:
        warnings.append(f"The contour is very small ({voxels} voxels), so the measurement is based on only a few "
                        "points and is more easily affected by image noise.")
    if dc or pc:
        raise ValueError("examples should be within the calibrated range")

    if outside:
        level, headline, label = "red", "Unable to determine", "Outside the range of either metal"
        explanation = ("The implant's HU is outside the range measured for both stainless steel and titanium, "
                       "so no material can be reported.")
    elif warnings:
        level, headline, label = "amber", side, "Result flagged"
        explanation = f"The implant's HU points to {side.lower()}, but the result is less certain than usual."
    else:
        level, headline, label = "green", side, "Clear result"
        explanation = (f"The implant's HU is clearly on the {side.lower()} side of the boundary for this "
                       "diameter and pixel size.")
    return dict(metric=metric, cutoff=cutoff, margin=(metric / cutoff - 1) * 100, lo_ti=lo_ti, hi_ss=hi_ss,
                lower=lower, upper=upper, side=side, warnings=warnings, level=level, headline=headline,
                label=label, explanation=explanation)


# --- HTML mock of MainWindow.xaml ------------------------------------------------------

CSS = """
body { margin: 0; padding: 24px; background: #fff; font-family: "Segoe UI", "Inter", "Noto Sans", sans-serif;
       font-size: 15px; color: #111; }
.win { width: 820px; border: 1px solid #888; background: #fff; box-shadow: 0 2px 10px rgba(0,0,0,.25); }
.title { display: flex; justify-content: space-between; padding: 8px 12px; font-size: 14px;
         border-bottom: 1px solid #e5e5e5; }
.title span.btns { letter-spacing: 34px; color: #333; }
.content { padding: 16px 20px 12px 20px; }
h1 { font-size: 22px; margin: 6px 0 4px 0; }
.sub { color: #555; margin-bottom: 14px; }
.row { display: grid; grid-template-columns: 250px 1fr auto; align-items: center; margin: 4px 0; }
.row label { padding-left: 6px; }
.box { border: 1px solid #aaa; padding: 3px 6px; background: #fff; }
.combo { border: 1px solid #aaa; padding: 3px 6px; background: linear-gradient(#f3f3f3, #e3e3e3);
         display: flex; justify-content: space-between; grid-column: 2 / 4; }
.btn { border: 1px solid #888; background: linear-gradient(#f0f0f0, #ddd); padding: 3px 10px; margin-left: 10px; }
.hint { grid-column: 2 / 4; color: #666; font-size: 12px; margin: 0 0 8px 0; }
.calc { display: inline-block; font-weight: bold; margin: 6px 0 10px 0; padding: 3px 20px; }
.results { border: 1px solid #ccc; padding: 14px; min-height: 380px; }
.card { border-radius: 4px; padding: 14px 18px; border-left: 6px solid; }
.green { background: #E8F5E9; border-color: #2E7D32; }
.amber { background: #FFF8E1; border-color: #F9A825; }
.red { background: #FDECEA; border-color: #C62828; }
.card .lm { color: #555; }
.card .hl { font-size: 32px; font-weight: bold; margin: 2px 0; }
.card .cl { font-weight: 600; margin-bottom: 6px; }
.card .why { font-weight: bold; margin: 10px 0 2px 0; }
.card ul { margin: 0; padding-left: 20px; }
.exp { margin-top: 14px; display: flex; align-items: center; gap: 8px; }
.exp .chev { width: 18px; height: 18px; border: 1.5px solid #222; border-radius: 50%; font-size: 10px;
             display: inline-flex; align-items: center; justify-content: center; }
.detail { margin: 6px 0 0 6px; }
.detail h3 { font-size: 15px; margin: 12px 0 4px 0; }
.dl { display: grid; grid-template-columns: 250px 1fr; row-gap: 2px; }
.dl .k { color: #444; }
.muted { color: #666; }
.dhint { color: #666; font-size: 12px; margin-top: 12px; }
.status { padding: 10px 0 2px 0; color: #333; }
"""


def _e(s):
    return html.escape(str(s))


def render_html(case, expanded):
    r = classify(case["p80"], case["p90"], case["voxels"], case["diameter"], case["pixel"])
    warnings = ""
    if r["warnings"]:
        items = "".join(f"<li>{_e(w)}</li>" for w in r["warnings"])
        warnings = f'<div class="why">Why this result was flagged</div><ul>{items}</ul>'
    detail = ""
    if expanded:
        detail = f"""
<div class="detail">
  <h3>Measured from the contour</h3>
  <div class="dl">
    <div class="k">Voxels in contour</div><div>{case['voxels']}</div>
    <div class="k">P80 / P90</div><div>{case['p80']:.0f} / {case['p90']:.0f} HU</div>
    <div class="k">avg(P80, P90)</div><div><b>{r['metric']:.0f} HU</b></div>
    <div class="k">Pixel size / FOV</div><div>{case['pixel']:g} mm / {case['fov']:.0f} mm</div>
    <div class="k">Diameter entered</div><div>{case['diameter']:g} mm</div>
  </div>
  <h3>Cutoff for this diameter and pixel size</h3>
  <div class="dl">
    <div class="k">Cutoff</div><div>{r['cutoff']:.0f} <span class="muted">HU (stainless steel above, titanium below)</span></div>
    <div class="k">Side of cutoff</div><div><b>{r['side']}</b></div>
    <div class="k">Margin from cutoff</div><div>{r['margin']:+.1f}%</div>
    <div class="k">Grey zone (&plusmn;10%)</div><div>{r['cutoff'] * (1 - GREY):.0f} - {r['cutoff'] * (1 + GREY):.0f} HU</div>
    <div class="k">Range seen (Ti low - SS high)</div><div>{r['lo_ti']:.0f} - {r['hi_ss']:.0f} HU</div>
    <div class="k">Reportable range</div><div>{r['lower']:.0f} - {r['upper']:.0f} <span class="muted">HU (range seen &plusmn;15%)</span></div>
  </div>
  <div class="dhint">The cutoff is interpolated from phantom scans on this site's CT at 4-16 mm and 0.62-1.37 mm pixel size; see the README for the method and its limits.</div>
</div>"""
    chev = "&#9650;" if expanded else "&#9660;"
    return f"""<!doctype html><html><head><meta charset="utf-8"><style>{CSS}</style></head><body>
<div class="win">
 <div class="title"><span>Implant Material Identifier</span><span class="btns">&#8212;&#9744;&#10005;</span></div>
 <div class="content">
  <h1>Implant Material Identifier</h1>
  <div class="sub">Estimates whether a metal implant is stainless steel or titanium.</div>
  <div class="row"><label>1. Patient ID</label><div class="box">MRN12345</div><div class="btn">Load Patient</div></div>
  <div class="row"><label>2. Structure set</label><div class="combo"><span>CT_1 (image: CT_1)</span><span>&#8964;</span></div></div>
  <div class="row"><label>3. Implant contour</label><div class="combo"><span>Implant_Rod</span><span>&#8964;</span></div></div>
  <div class="row"><label>4. Rod diameter (mm)</label><div class="box" style="grid-column:2/4">{case['diameter']:g}</div></div>
  <div class="row"><div></div><div class="hint">4-16 mm</div></div>
  <div class="btn calc">Identify material</div>
  <div class="results">
   <div class="card {r['level']}">
    <div class="lm">Likely material</div>
    <div class="hl">{_e(r['headline'])}</div>
    <div class="cl">{_e(r['label'])}</div>
    <div>{_e(r['explanation'])}</div>
    {warnings}
   </div>
   <div class="exp"><span class="chev">{chev}</span>Detailed breakdown</div>
   {detail}
  </div>
  <div class="status">Done.</div>
 </div>
</div></body></html>"""


# Green: phantom 10 mm Ti at 1.073 mm pixels (1500 HU contour) - also FakeEsapiPatientService's data.
TITANIUM = dict(p80=8402, p90=8650, voxels=296, diameter=10, pixel=1.073, fov=549)
# Amber: phantom 4 mm SS at 1.367 mm pixels (1000 HU contour) - a 64-voxel structure.
FLAGGED = dict(p80=11916.6, p90=14235.9, voxels=64, diameter=4, pixel=1.367, fov=700)
# Red: made-up values well above stainless steel, e.g. a denser metal.
OUTSIDE = dict(p80=23500, p90=25500, voxels=2400, diameter=10, pixel=0.779, fov=399)

IMAGES = [
    ("ui_result_titanium.png", TITANIUM, False),
    ("ui_result_flagged.png", FLAGGED, False),
    ("ui_result_outside.png", OUTSIDE, False),
    ("ui_detailed_breakdown.png", TITANIUM, True),
]


def find_chrome(arg):
    for c in (arg, os.environ.get("CHROME"), shutil.which("chromium"), shutil.which("chromium-browser"),
              shutil.which("google-chrome")):
        if c:
            return c
    raise SystemExit("No Chromium found: pass --chrome /path/to/chrome or set CHROME.")


def screenshot(chrome, page_html, out_png):
    with tempfile.TemporaryDirectory() as tmp:
        page = os.path.join(tmp, "page.html")
        raw = os.path.join(tmp, "raw.png")
        with open(page, "w", encoding="utf-8") as f:
            f.write(page_html)
        subprocess.run([chrome, "--headless", "--no-sandbox", "--disable-gpu", "--hide-scrollbars",
                        "--force-device-scale-factor=1", "--window-size=900,1600",
                        f"--screenshot={raw}", "file://" + page],
                       check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        img = Image.open(raw).convert("RGB")
        # Crop to the window (everything that isn't the white page background), plus its shadow.
        bbox = ImageChops.difference(img, Image.new("RGB", img.size, (255, 255, 255))).getbbox()
        pad = 6
        img.crop((max(bbox[0] - pad, 0), max(bbox[1] - pad, 0),
                  min(bbox[2] + pad, img.width), min(bbox[3] + pad, img.height))).save(out_png, optimize=True)


def main():
    ap = argparse.ArgumentParser(description=__doc__.strip().splitlines()[0])
    ap.add_argument("--chrome", help="path to a Chromium or Chrome binary")
    chrome = find_chrome(ap.parse_args().chrome)
    os.makedirs(OUT_DIR, exist_ok=True)
    for name, case, expanded in IMAGES:
        out = os.path.join(OUT_DIR, name)
        screenshot(chrome, render_html(case, expanded), out)
        print("wrote", os.path.relpath(out, ROOT))


if __name__ == "__main__":
    main()
