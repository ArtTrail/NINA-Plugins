"""
Builds OptimizeExposure_Lesson.pdf -- an illustrated lesson on ADC bit depth vs full well,
gain, ADU scale, the peak pixel, and seeing/airmass headroom, as used by the
"Optimize Exposure for Photometry" NINA plugin.

Usage:  python make_lesson.py <sample_raw_light.fits>
The sample frame (a raw NINA light from the ASI183MM Pro, gain 0) supplies the real-data
figures. Output is written next to this script.
"""
import sys, os, math
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.patches import FancyBboxPatch, Rectangle, FancyArrowPatch
from astropy.io import fits

from reportlab.lib.pagesizes import letter
from reportlab.lib.units import inch
from reportlab.lib import colors
from reportlab.lib.styles import ParagraphStyle
from reportlab.lib.enums import TA_CENTER
from reportlab.platypus import (SimpleDocTemplate, Paragraph, Spacer, Image, PageBreak,
                                Table, TableStyle, KeepTogether)
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont

HERE = os.path.dirname(os.path.abspath(__file__))
FIG = os.path.join(HERE, "_fig")
os.makedirs(FIG, exist_ok=True)
OUT = os.path.join(HERE, "OptimizeExposure_Lesson.pdf")

# ---- Real camera facts (read from the sample frame's header; ASI183MM Pro at gain 0) ----
FITS_PATH = sys.argv[1] if len(sys.argv) > 1 else None
hdr = fits.getheader(FITS_PATH)
data = fits.getdata(FITS_PATH).astype(np.float64)
EGAIN = float(hdr["EGAIN"])                     # e- per ADU
CAMERA = hdr.get("INSTRUME", "camera")
GAINSET = hdr.get("GAIN", "?")
vals = data.astype(np.int64).ravel()
orv = int(np.bitwise_or.reduce(vals[vals > 0]))
ADU_SCALE = orv & -orv                          # lowest set bit across all pixels
ADC_BITS = 16 - int(round(math.log2(ADU_SCALE)))
ADC_MAX = 2 ** ADC_BITS - 1                     # 4095 for 12-bit
CEIL_E = 65535 / ADU_SCALE * EGAIN              # the plugin's ADC ceiling (electrons)
DATASHEET_FW = 15000.0                          # ZWO's listed full well for the ASI183

BLUE, ORANGE, GREEN, RED, GREY, DARK = "#2a6fb0", "#e8892b", "#2e9b55", "#c8323c", "#8a8f98", "#1f2933"
plt.rcParams.update({"font.family": "Arial", "font.size": 11, "axes.spines.top": False,
                     "axes.spines.right": False, "figure.dpi": 150})

def save(fig, name):
    p = os.path.join(FIG, name)
    fig.savefig(p, bbox_inches="tight", dpi=200)
    plt.close(fig)
    return p

# ---------------------------------------------------------------- Figure 1: photon -> electron -> count
def fig_chain():
    fig, ax = plt.subplots(figsize=(9, 2.6))
    ax.set_xlim(0, 10); ax.set_ylim(0, 3); ax.axis("off")
    boxes = [(0.2, "Light\n(photons)", "#f4d35e"), (2.7, "Pixel\n(collects electrons)", "#9cc5e8"),
             (5.2, "ADC\n(measures & rounds)", "#f2b880"), (7.7, "FITS file\n(number = ADU)", "#b7e1c1")]
    for x, t, c in boxes:
        ax.add_patch(FancyBboxPatch((x, 0.9), 2.0, 1.3, boxstyle="round,pad=0.05", fc=c, ec=DARK))
        ax.text(x + 1.0, 1.55, t, ha="center", va="center", fontsize=11, weight="bold")
    for x, lab in [(2.25, "about 1 electron\nper detected photon"), (4.75, "count the\nelectrons"),
                   (7.25, f"\u00f7 gain\n({EGAIN:.2f} e\u2212 per ADU)")]:
        ax.annotate("", xy=(x + 0.4, 1.55), xytext=(x, 1.55), arrowprops=dict(arrowstyle="-|>", lw=2, color=DARK))
        ax.text(x + 0.2, 0.45, lab, ha="center", va="center", fontsize=8.5, color=DARK)
    return save(fig, "f1_chain.png")

# ---------------------------------------------------------------- Figure 2: bucket and ruler
def fig_bucket_ruler():
    fig, axes = plt.subplots(1, 2, figsize=(9, 4.2), gridspec_kw={"width_ratios": [1, 1.25]})
    # Bucket
    ax = axes[0]; ax.set_xlim(0, 4); ax.set_ylim(0, 17000); ax.axis("off")
    ax.add_patch(Rectangle((1, 0), 2, DATASHEET_FW, fc="white", ec=DARK, lw=2))
    ax.add_patch(Rectangle((1, 0), 2, 9000, fc="#9cc5e8", ec="none"))
    ax.plot([1, 3], [DATASHEET_FW] * 2, color=BLUE, lw=3)
    ax.text(2, DATASHEET_FW + 500, f"Bucket is full at\n~{DATASHEET_FW:,.0f} e\u2212 (datasheet)", ha="center", fontsize=10, color=BLUE, weight="bold")
    ax.text(2, 4500, "electrons\ncollected", ha="center", va="center", fontsize=10)
    ax.set_title("1. The PIXEL: a bucket", fontsize=12, weight="bold", loc="left")
    # Ruler
    ax = axes[1]; ax.set_xlim(0, 10); ax.set_ylim(0, 10); ax.axis("off")
    ax.set_title(f"2. The ADC: a ruler with {ADC_MAX + 1:,} marks ({ADC_BITS}-bit)", fontsize=12, weight="bold", loc="left")
    ax.add_patch(Rectangle((0.5, 4), 9, 1.2, fc="#fbe3c8", ec=DARK, lw=1.5))
    for i in range(0, 41):
        x = 0.5 + 9 * i / 40
        ax.plot([x, x], [4, 4.35 if i % 5 else 4.6], color=DARK, lw=0.8)
    ax.text(0.5, 3.4, "0", ha="center", fontsize=10); ax.text(9.5, 3.4, f"{ADC_MAX:,}", ha="center", fontsize=10, weight="bold")
    ax.text(5, 6.2, f"Each mark = {EGAIN:.2f} electrons  (the GAIN, EGAIN)", ha="center", fontsize=10.5)
    ax.text(5, 2.2, f"Longest measurable = {ADC_MAX:,} marks \u00d7 {EGAIN:.2f} e\u2212 = {ADC_MAX * EGAIN:,.0f} e\u2212",
            ha="center", fontsize=10.5, color=ORANGE, weight="bold")
    ax.text(5, 1.0, "Anything more reads as the top mark: clipped", ha="center", fontsize=10, color=RED)
    return save(fig, "f2_bucket_ruler.png")

# ---------------------------------------------------------------- Figure 3: 12 bits in a 16-bit box
def fig_bits():
    fig, ax = plt.subplots(figsize=(9, 3.3)); ax.set_xlim(-0.5, 17.5); ax.set_ylim(-0.9, 4.4); ax.axis("off")
    adc_val = 1234
    bits12 = format(adc_val, "012b"); bits16 = bits12 + "0000"
    ax.text(-0.4, 3.6, f"ADC reading ({ADC_BITS}-bit):  {adc_val}", fontsize=11, weight="bold")
    for i, b in enumerate(bits12):
        ax.add_patch(Rectangle((i + 4, 2.4), 0.95, 0.9, fc="#f2b880", ec=DARK)); ax.text(i + 4.47, 2.85, b, ha="center", va="center", fontsize=12, family="monospace")
    ax.text(-0.4, -0.45, f"Stored in the 16-bit FITS:  {adc_val * 16:,}  (= {adc_val} \u00d7 16)", fontsize=11, weight="bold")
    for i, b in enumerate(bits16):
        fc = "#f2b880" if i < 12 else "#d9d9d9"
        ax.add_patch(Rectangle((i, 0.25), 0.95, 0.9, fc=fc, ec=DARK)); ax.text(i + 0.47, 0.7, b, ha="center", va="center", fontsize=12, family="monospace")
    ax.annotate("", xy=(0.5, 1.2), xytext=(4.5, 2.35), arrowprops=dict(arrowstyle="-|>", lw=1.5, color=GREY))
    ax.text(14, 1.55, "4 padding bits, always 0\n\u2192 every value is a multiple of 16", ha="center", fontsize=9.5, color=DARK)
    return save(fig, "f3_bits.png")

# ---------------------------------------------------------------- Figure 4: two ceilings vs gain
def fig_two_ceilings():
    g = np.linspace(0.3, 6, 400)
    adc = ADC_MAX * g
    eff = np.minimum(adc, DATASHEET_FW)
    cross = DATASHEET_FW / ADC_MAX
    fig, ax = plt.subplots(figsize=(8.5, 4.6))
    ax.plot(g, adc, color=ORANGE, lw=2.5, label=f"ADC ceiling = {ADC_MAX:,} \u00d7 gain  (the ruler)")
    ax.axhline(DATASHEET_FW, color=BLUE, lw=2.5, label=f"Pixel capacity \u2248 {DATASHEET_FW:,.0f} e\u2212  (the bucket)")
    ax.plot(g, eff, color=DARK, lw=6, alpha=0.18, label="Real limit = whichever is LOWER")
    ax.axvline(cross, color=GREY, ls=":", lw=1.3)
    ax.text(cross - 0.08, 900, f"cross-over\n{cross:.2f} e\u2212/ADU", fontsize=9, color=GREY, ha="right")
    ax.plot([EGAIN], [ADC_MAX * EGAIN], "o", ms=10, color=RED, zorder=5)
    ax.annotate(f"Your ASI183 at gain {GAINSET}:\nEGAIN {EGAIN:.2f} \u2192 ADC fills at {ADC_MAX * EGAIN:,.0f} e\u2212,\njust BEFORE the bucket ({DATASHEET_FW:,.0f})",
                xy=(EGAIN, ADC_MAX * EGAIN), xytext=(4.05, 6500), fontsize=9.5,
                arrowprops=dict(arrowstyle="-|>", color=RED), color=RED)
    ax.fill_between(g, 0, eff, where=g < cross, color=ORANGE, alpha=0.07)
    ax.fill_between(g, 0, eff, where=g >= cross, color=BLUE, alpha=0.07)
    ax.text(1.3, 16200, "ADC runs out first\n(normal & high camera gain)", fontsize=9.5, color=ORANGE, ha="center")
    ax.text(5.1, 16200, "Bucket runs out first\n(lowest gain)", fontsize=9.5, color=BLUE, ha="center")
    ax.set_xlabel("Gain, EGAIN (electrons per ADU)   \u2190 higher camera Gain setting   |   lower camera Gain setting \u2192", fontsize=9.5)
    ax.set_ylabel("Electrons a pixel can record")
    ax.set_ylim(0, 19500); ax.set_xlim(0.3, 6)
    ax.legend(loc="lower right", fontsize=9, frameon=False)
    return save(fig, "f4_two_ceilings.png")

# ---------------------------------------------------------------- Figure 5: real star -- peak vs total
def fig_real_star():
    sky = float(np.median(data))
    from scipy.ndimage import uniform_filter
    sm = uniform_filter(data, size=5)            # 5x5 average: a star, not a lone hot pixel
    m = 40; sm[:m, :] = sm[-m:, :] = 0; sm[:, :m] = sm[:, -m:] = 0
    y, x = np.unravel_index(np.argmax(sm), sm.shape)
    r = 18
    cut = data[y - r:y + r + 1, x - r:x + r + 1]
    e = (cut - sky) / ADU_SCALE * EGAIN
    peak_e = e.max()
    yy, xx = np.mgrid[-r:r + 1, -r:r + 1]; rr = np.hypot(xx, yy)
    total_e = e[rr <= 10].sum()
    fig, axes = plt.subplots(1, 2, figsize=(9.6, 3.8), gridspec_kw={"width_ratios": [1, 1.4], "wspace": 0.35})
    im = axes[0].imshow(np.clip(e, 0, None) ** 0.5, cmap="gray", origin="lower")
    axes[0].add_patch(plt.Circle((r, r), 10, fill=False, color=GREEN, lw=2))
    axes[0].set_title("Brightest star in your frame", fontsize=11, weight="bold"); axes[0].axis("off")
    prof = e[r, :]
    axes[1].bar(np.arange(-r, r + 1), prof, color=BLUE, width=0.9)
    axes[1].axhline(CEIL_E, color=RED, lw=2, ls="--"); axes[1].text(-r, CEIL_E * 1.02, f"full well {CEIL_E:,.0f} e\u2212", color=RED, fontsize=9)
    axes[1].annotate(f"PEAK = {peak_e:,.0f} e\u2212\n= {peak_e / CEIL_E * 100:.0f}% of full well",
                     xy=(0, prof.max()), xytext=(5, prof.max() * 1.25), fontsize=9.5, arrowprops=dict(arrowstyle="-|>"))
    axes[1].set_ylim(0, CEIL_E * 1.12)
    axes[1].set_xlabel("pixels across the star's centre"); axes[1].set_ylabel("electrons per pixel")
    axes[1].set_title(f"Slice through it (10 s, filter {hdr.get('FILTER', '')})", fontsize=11, weight="bold")
    return save(fig, "f5_real_star.png"), peak_e, total_e

# ---------------------------------------------------------------- Figure 6: seeing squeezes the peak
def fig_seeing():
    x = np.linspace(-12, 12, 500); scale = 0.257
    fig, ax = plt.subplots(figsize=(8.5, 3.8))
    flux = 1.0
    for fw_as, col, lab in [(3.0, GREY, "3.0\" seeing"), (2.0, RED, "2.0\" seeing (sharper)")]:
        s = (fw_as / scale) / 2.3548
        s3 = (3.0 / scale) / 2.3548
        # slice through a 2-D Gaussian of fixed total light: centre height ~ 1 / sigma^2
        prof = np.exp(-x ** 2 / (2 * s ** 2)) * (s3 / s) ** 2
        ax.plot(x, prof * 40, color=col, lw=2.5, label=lab)
    ax.axhline(100, color=RED, ls="--", lw=1.3); ax.text(8.5, 102, "full well", color=RED, fontsize=9)
    ax.axhline(40, color=GREY, ls=":", lw=1); ax.text(8.5, 42, "peak 40%", color=GREY, fontsize=9)
    ax.axhline(90, color=RED, ls=":", lw=1); ax.text(8.5, 92, "peak 90%", color=RED, fontsize=9)
    ax.set_xlabel("pixels across the star"); ax.set_ylabel("brightest pixel, % of full well")
    ax.set_ylim(0, 112); ax.legend(frameon=False, loc="upper left", bbox_to_anchor=(0, 0.86))
    ax.set_title("Same star, same total light, sharper seeing \u2192 taller peak (\u00d7 2.25 here)", fontsize=11, weight="bold")
    return save(fig, "f6_seeing.png")

# ---------------------------------------------------------------- Figure 7: airmass brightening
def fig_airmass():
    alt = np.linspace(20, 85, 300); h = np.radians(alt)
    X = 1 / (np.sin(h) + 0.50572 * (alt + 6.07995) ** -1.6364)
    fig, axes = plt.subplots(1, 2, figsize=(9, 3.6))
    axes[0].plot(alt, X, color=BLUE, lw=2.5); axes[0].set_xlabel("altitude (degrees)"); axes[0].set_ylabel("airmass")
    axes[0].set_title("Lower in the sky = more air", fontsize=11, weight="bold")
    for k, col, lab in [(0.25, GREEN, "V (k = 0.25)"), (0.15, RED, "R (k = 0.15)"), (0.35, BLUE, "B (k = 0.35)")]:
        Xmin = 1 / (math.sin(math.radians(70)) + 0.50572 * (70 + 6.07995) ** -1.6364)
        f = 10 ** (0.4 * k * (X - Xmin))
        axes[1].plot(alt, f, color=col, lw=2.2, label=lab)
    axes[1].axvline(70, color=GREY, ls=":"); axes[1].text(69, 1.45, "highest point\n(70\u00b0)", fontsize=8.5, color=GREY, ha="right")
    axes[1].set_xlabel("altitude at the test frame"); axes[1].set_ylabel("brightening by 70\u00b0")
    axes[1].set_title("How much brighter at the top", fontsize=11, weight="bold"); axes[1].legend(frameon=False, fontsize=9)
    axes[1].set_xlim(20, 72)
    return save(fig, "f7_airmass.png")

# ---------------------------------------------------------------- Figure 8: putting it together
def fig_waterfall():
    fig, ax = plt.subplots(figsize=(8.5, 3.6))
    now = 18.2; s = 2.10; a = 1.05
    steps = [("Peak now\n(test frame)", now, BLUE), (f"\u00d7 seeing {s:.2f}", now * s, ORANGE), (f"\u00d7 airmass {a:.2f}", now * s * a, GREEN)]
    for i, (lab, v, c) in enumerate(steps):
        ax.bar(i, v, color=c, width=0.55); ax.text(i, v / 2, f"{v:.0f}%", ha="center", va="center", fontsize=12, weight="bold", color="white")
    ax.axhline(40, color=DARK, ls="--"); ax.text(2.35, 41, "Target peak 40%", fontsize=9.5)
    ax.axhline(100, color=RED, ls="--"); ax.text(2.35, 101, "full well", fontsize=9.5, color=RED)
    ax.set_xticks(range(3)); ax.set_xticklabels([t[0] for t in steps]); ax.set_ylim(0, 110)
    ax.set_ylabel("brightest pixel, % of full well")
    ax.set_title("The exposure is chosen so the WORST case lands on the target", fontsize=11, weight="bold")
    return save(fig, "f8_waterfall.png")

# ================================================================ PDF
pdfmetrics.registerFont(TTFont("Arial", r"C:\Windows\Fonts\arial.ttf"))
pdfmetrics.registerFont(TTFont("Arial-Bold", r"C:\Windows\Fonts\arialbd.ttf"))
pdfmetrics.registerFont(TTFont("Arial-Italic", r"C:\Windows\Fonts\ariali.ttf"))
from reportlab.pdfbase.pdfmetrics import registerFontFamily
registerFontFamily("Arial", normal="Arial", bold="Arial-Bold", italic="Arial-Italic", boldItalic="Arial-Bold")

ss = {
    "title": ParagraphStyle("t", fontName="Arial-Bold", fontSize=24, leading=29, textColor=colors.HexColor(DARK), spaceAfter=6),
    "sub": ParagraphStyle("s", fontName="Arial", fontSize=12.5, leading=17, textColor=colors.HexColor("#4a5560"), spaceAfter=14),
    "h1": ParagraphStyle("h1", fontName="Arial-Bold", fontSize=16, leading=20, textColor=colors.HexColor(BLUE), spaceBefore=14, spaceAfter=6, keepWithNext=1),
    "h2": ParagraphStyle("h2", fontName="Arial-Bold", fontSize=12.5, leading=16, textColor=colors.HexColor(DARK), spaceBefore=8, spaceAfter=4, keepWithNext=1),
    "body": ParagraphStyle("b", fontName="Arial", fontSize=10.5, leading=15, spaceAfter=7),
    "cap": ParagraphStyle("c", fontName="Arial-Italic", fontSize=9, leading=12, textColor=colors.HexColor("#4a5560"), alignment=TA_CENTER, spaceAfter=10),
    "box": ParagraphStyle("x", fontName="Arial", fontSize=10.5, leading=15),
}
def P(t, s="body"): return Paragraph(t, ss[s])
def fig(path, w=6.6, cap=None):
    from PIL import Image as PI
    iw, ih = PI.open(path).size
    out = [Image(path, width=w * inch, height=w * inch * ih / iw)]
    if cap: out.append(P(cap, "cap"))
    return KeepTogether(out)
def callout(text, color="#eaf2fb", border=BLUE):
    t = Table([[Paragraph(text, ss["box"])]], colWidths=[6.6 * inch])
    t.setStyle(TableStyle([("BACKGROUND", (0, 0), (-1, -1), colors.HexColor(color)),
                           ("BOX", (0, 0), (-1, -1), 1.2, colors.HexColor(border)),
                           ("LEFTPADDING", (0, 0), (-1, -1), 10), ("RIGHTPADDING", (0, 0), (-1, -1), 10),
                           ("TOPPADDING", (0, 0), (-1, -1), 8), ("BOTTOMPADDING", (0, 0), (-1, -1), 8)]))
    return KeepTogether([t, Spacer(1, 10)])
def table(rows, widths):
    t = Table([[Paragraph(str(c), ss["box"]) for c in r] for r in rows], colWidths=[w * inch for w in widths])
    t.setStyle(TableStyle([("BACKGROUND", (0, 0), (-1, 0), colors.HexColor("#dbe7f3")),
                           ("GRID", (0, 0), (-1, -1), 0.5, colors.HexColor("#b8c4d0")),
                           ("VALIGN", (0, 0), (-1, -1), "TOP"),
                           ("TOPPADDING", (0, 0), (-1, -1), 4), ("BOTTOMPADDING", (0, 0), (-1, -1), 4)]))
    return KeepTogether([t, Spacer(1, 10)])

f1, f2, f3, f4 = fig_chain(), fig_bucket_ruler(), fig_bits(), fig_two_ceilings()
f5, peak_e, total_e = fig_real_star()
f6, f7, f8 = fig_seeing(), fig_airmass(), fig_waterfall()

e_ = "e<super>\u2212</super>"
story = [
    P("Exposure, Full Well and Headroom", "title"),
    P("A plain-language lesson for the <b>Optimize Exposure for Photometry</b> NINA plugin \u2014 "
      f"with worked numbers from your own {CAMERA} at gain {GAINSET}.", "sub"),
    callout("<b>The one-sentence version.</b> A pixel can only record so much light before it saturates. "
            "That limit (the <b>full well</b>) is set by whichever runs out first: the pixel itself (the <b>bucket</b>) or "
            "the camera's digitiser (the <b>ruler</b>). The plugin finds that limit from each test frame, then picks an "
            "exposure that keeps the target's <b>brightest pixel</b> safely below it \u2014 even if the star gets brighter later in the night."),

    P("1. From light to a number", "h1"),
    P("Every pixel value in a FITS file is the end of a short chain. Light hits the pixel and frees electrons. "
      "The camera's <b>ADC</b> (analog-to-digital converter) measures that charge and turns it into a whole number, called an "
      f"<b>ADU</b> (analog-to-digital unit, or just \u201ccount\u201d). The <b>gain</b> says how many electrons make one count. "
      f"NINA writes it into every FITS header as <b>EGAIN</b>. Your frame says <b>EGAIN = {EGAIN:.2f}</b>: every count stands for {EGAIN:.2f} electrons."),
    fig(f1, 6.6, "Figure 1. Photons become electrons, the ADC turns electrons into counts, counts go in the file."),
    callout("<b>Two different \u201cgains\u201d.</b> The camera's <b>Gain setting</b> in NINA (yours is "
            f"{GAINSET}) is a knob. <b>EGAIN</b> is the result of that knob: electrons per count. A higher Gain setting gives a "
            "<i>smaller</i> EGAIN (fewer electrons per count). The plugin only ever uses EGAIN.", "#fff6e8", ORANGE),

    P("2. Two ceilings: the bucket and the ruler", "h1"),
    P("A pixel can fail to record more light for two separate reasons, and it helps to picture them as two different objects:"),
    P(f"<b>The bucket (the pixel).</b> The silicon can only hold so many electrons. That is the <b>physical full well</b> printed on "
      f"the camera's datasheet. For the ASI183 it is listed as about <b>{DATASHEET_FW:,.0f} {e_}</b>."),
    P(f"<b>The ruler (the ADC).</b> The ADC can only count up to a fixed top number. Yours is a <b>{ADC_BITS}-bit</b> ADC, so it "
      f"counts from 0 to <b>{ADC_MAX:,}</b> ({ADC_MAX + 1:,} marks). Each mark is worth EGAIN electrons, so the ruler's full "
      f"length in electrons is {ADC_MAX:,} \u00d7 {EGAIN:.2f} = <b>{ADC_MAX * EGAIN:,.0f} {e_}</b>."),
    fig(f2, 6.6, "Figure 2. The bucket is a property of the pixel. The ruler's length in electrons is the ADC's top count times the gain."),
    P("Whichever one runs out first is the real limit. If the bucket overflows, extra light is lost. If the ruler runs out, "
      "every pixel past the end reads the same top number. Either way the brightest pixel is <b>clipped</b> and the photometry is ruined."),

    P("3. Bit depth is not full well", "h1"),
    P("This is the part that is easy to mix up. <b>Bit depth</b> says how many marks are on the ruler: 12 bits = 4,096 marks, "
      "14 bits = 16,384, 16 bits = 65,536. It is a <i>count</i>, not an amount of light. <b>Full well</b> is an amount of light, in "
      "electrons. The two only connect through the gain:"),
    callout(f"<b>ADC ceiling (electrons) = top count \u00d7 EGAIN</b><br/>"
            f"Your camera at gain {GAINSET}: {ADC_MAX:,} \u00d7 {EGAIN:.2f} = <b>{ADC_MAX * EGAIN:,.0f} {e_}</b><br/>"
            f"The same camera at a Gain setting where EGAIN = 1.00: {ADC_MAX:,} \u00d7 1.00 = only <b>{ADC_MAX:,} {e_}</b>"),
    P("So the same 12-bit ADC can hold very different amounts of light depending on the Gain setting. Turning the Gain up makes "
      "each mark smaller, so the ruler covers fewer electrons and the pixel clips sooner, even though the bucket is just as big."),

    P("4. Why your 16-bit file holds 12-bit numbers", "h1"),
    P(f"NINA always saves into a 16-bit FITS file (the header says <b>BITPIX = 16</b>), whatever the camera's real bit depth. A "
      f"{ADC_BITS}-bit camera has 4 bits to spare, so the camera shifts its reading up to fill the 16-bit box: every value is "
      f"multiplied by <b>{ADU_SCALE}</b>. The bottom 4 bits are always zero."),
    fig(f3, 6.4, "Figure 3. A 12-bit reading stored in a 16-bit box. The four grey bits are padding and always 0."),
    P(f"That is how the plugin (and FluxLab) learn the real bit depth without asking you: they check whether <i>every</i> pixel "
      f"is a multiple of 16. In your frame they all are, so the <b>ADU scale is {ADU_SCALE}</b> and the ADC is {ADC_BITS}-bit. "
      f"The top stored value is 65,535 \u00f7 {ADU_SCALE} \u2248 {ADC_MAX:,} real counts. So the plugin's full-well formula is:"),
    callout(f"<b>full well = 65,535 \u00f7 ADU scale \u00d7 EGAIN</b> = 65,535 \u00f7 {ADU_SCALE} \u00d7 {EGAIN:.2f} = <b>{CEIL_E:,.0f} {e_}</b><br/>"
            f"(BITPIX and the pixel values give the ADU scale; the header gives EGAIN. Nothing to type in.)<br/>"
            f"<font size=9>It differs from the {ADC_MAX * EGAIN:,.0f} above only by rounding: 65,535 \u00f7 {ADU_SCALE} = {65535 / ADU_SCALE:,.2f}, not exactly {ADC_MAX:,}.</font>"),
    P("If the ADU scale were skipped, the plugin would think the ruler was 16 times longer than it is and would let stars clip "
      "long before it warned you. That is why this check matters."),

    P("5. Which ceiling limits your camera?", "h1"),
    P("Put both ceilings on one chart against the gain, and the real limit is simply the lower line:"),
    fig(f4, 5.4, "Figure 4. The ADC ceiling rises with EGAIN; the bucket is flat. The real limit (shaded) is the lower of the two."),
    P(f"At gain {GAINSET} your EGAIN is {EGAIN:.2f}, just left of the cross-over ({DATASHEET_FW / ADC_MAX:.2f}). So the ADC runs out at about "
      f"{ADC_MAX * EGAIN:,.0f} {e_}, a hair <i>before</i> the bucket at {DATASHEET_FW:,.0f}. At any higher Gain setting the ADC "
      "runs out even sooner. The bucket would only be the limit at a Gain setting lower than you can choose on this camera, or on "
      "a different camera whose cross-over sits elsewhere."),
    callout("<b>What this means for the Pixel full well setting.</b> Leave it at <b>0</b>. The plugin then uses the ADC ceiling, "
            "which is the true limit for your camera at every Gain setting. Fill it in (with the datasheet figure) only for a camera "
            "and Gain setting where the bucket is the smaller of the two. Then the plugin uses whichever is lower.", "#eaf7ee", GREEN),

    P("6. The peak: the pixel that matters", "h1"),
    P("A star is not one pixel. Its light is spread over a small blob, brightest in the middle. Photometry adds up <i>all</i> of "
      "it (the <b>total</b>), but saturation happens in the <i>single brightest pixel</i>: the <b>peak</b>. That is why the "
      "plugin controls the peak, and why its target is a percent of full well."),
    fig(f5, 6.6, f"Figure 5. The brightest star in your sample frame. The peak is {peak_e:,.0f} {e_} ({peak_e / CEIL_E * 100:.0f}% of full well); "
                 f"the whole star inside the green circle adds up to about {total_e:,.0f} {e_}."),
    P("<b>Target peak</b> is where the plugin aims that brightest pixel. 40\u201350% is a good place: plenty of signal for a precise "
      "measurement, and room to spare before saturation. Going much higher gains little precision and risks clipping."),

    P("7. Headroom: why the peak climbs later", "h1"),
    P("The test frame is taken once, at the start of a block. Over the next hours the same star's peak can climb for two reasons. "
      "The plugin allows for both. That allowance is the <b>headroom</b>."),
    P("Seeing gets sharper", "h2"),
    P("Seeing blurs a star. When the air steadies, the same light is squeezed into fewer pixels, so the peak rises even though the "
      "star is no brighter. The rise is the square of the improvement: going from 3\u2033 to 2\u2033 seeing raises the peak by "
      "(3 \u00f7 2)\u00b2 = <b>2.25\u00d7</b>. A frame at a comfortable 40% would hit 90%."),
    fig(f6, 5.3, "Figure 6. Both curves hold the same total light. Sharper seeing makes the centre taller."),
    P("This is the most common reason frames saturate partway through a run. FluxLab's analysis of a TOI-4463 sequence showed the "
      "peak climbing from 51% to 94% of full well as the seeing tightened, while the airmass was actually getting worse."),
    P("In <b>Best seeing</b> mode the plugin measures how sharp the star is in the test frame, compares it with the <b>Best seeing</b> "
      "value you enter (the sharpest your site realistically gets), and squares the ratio. If the test frame is already sharper "
      "than that, the allowance is 1\u00d7 (no change). <b>Multiplier</b> mode lets you state the rise directly instead."),
    P("Lower airmass", "h2"),
    P("Near the horizon, starlight passes through more air and is dimmed more. As a target climbs toward the meridian it brightens. "
      "How much depends on how high it gets and on the filter: blue light is dimmed more than red. That is the "
      "<b>extinction</b>, in magnitudes per airmass."),
    fig(f7, 6.6, "Figure 7. Left: airmass vs altitude. Right: brightening if the target rises to 70\u00b0 after the test frame."),
    P("The plugin uses your site's latitude and longitude (from the NINA profile) to find the highest the target gets within the "
      "<b>Airmass look-ahead</b> window, and allows for that brightening. A target already near its highest point gets almost no allowance."),

    P("8. Putting it together", "h1"),
    P("The plugin multiplies the two allowances into one headroom factor, then chooses the exposure so the <b>worst-case</b> "
      "peak (today's peak \u00d7 headroom) lands on your Target peak:"),
    fig(f8, 6.2, "Figure 8. A worked example: an 18% peak now becomes 40% in the worst case, exactly on target."),
    P("The result line on the instruction shows all of this. For the example above it would read:"),
    callout("<b>Converged: set 42.30s</b> (peak ~18% of full well now, ~40% worst case; headroom x2.20 = seeing x2.10 "
            "(now 2.9\", best 2.0\") * airmass x1.05 (X 1.40 now, 1.12 lowest in 3h, k 0.15))", "#f3f4f6", GREY),
    P("Reading it: the test frame's peak was 18%. Seeing could sharpen from 2.9\u2033 to 2.0\u2033 (\u00d72.10), and the target will "
      "climb from airmass 1.40 to 1.12 (\u00d71.05). Together that is \u00d72.20, so 18% now becomes 40% at worst, which is "
      "the target. <b>A low \u201cpeak now\u201d is normal and intended</b> when headroom is on."),

    P("9. Quick reference", "h1"),
    table([["Term", "What it means", "Where the plugin gets it"],
           ["Electron (e<super>\u2212</super>)", "The real unit of light collected by a pixel.", "\u2014"],
           ["ADU / count", "The whole number the ADC writes for a pixel.", "The image"],
           ["EGAIN", "Electrons per count, set by the camera's Gain setting.", "FITS header"],
           ["Bit depth", "How many counts the ADC can make (12-bit = 0\u20134,095). A count, not an amount of light.", "Worked out from the pixels"],
           ["ADU scale", "How much the camera multiplied each count to fill the 16-bit file (16 for 12-bit).", "Worked out from the pixels"],
           ["ADC ceiling", "Top count \u00d7 EGAIN, in electrons: the ruler's length.", "Calculated"],
           ["Pixel capacity", "How many electrons the pixel can physically hold: the bucket.", "Pixel full well field (optional)"],
           ["Full well", "The lower of the two ceilings: the real saturation limit.", "Calculated"],
           ["Peak", "The star's single brightest pixel; the one that saturates first.", "Measured on the test frame"],
           ["Headroom", "How much the peak may still climb (sharper seeing \u00d7 lower airmass).", "Calculated each pass"]],
          [1.25, 3.25, 2.1]),
    table([["Setting", "Plain meaning", "Suggested"],
           ["Target peak", "Where the brightest pixel should land, worst case.", "40\u201350%"],
           ["Seeing headroom", "How to allow for sharper seeing.", "Best seeing"],
           ["Best seeing (\u2033)", "Sharpest seeing your site realistically gets.", "Your good-night FWHM"],
           ["Multiplier", "Fixed rise allowance (Multiplier mode only).", "1.5"],
           ["Airmass look-ahead", "Hours ahead to look for the target climbing.", "Length of the block"],
           ["Extinction", "How much the air dims stars per airmass. 0 = typical for the filter.", "0"],
           ["Pixel full well", "Datasheet pixel capacity. 0 = use the ADC ceiling.", "0 for your ASI183"],
           ["Exp range", "Shortest / longest exposure allowed.", "Long enough for faint targets"]],
          [1.45, 3.45, 1.7]),
    P(f"<font size=8.5 color='#6b7480'>Numbers in this lesson come from a raw NINA light frame ({CAMERA}, gain {GAINSET}, "
      f"EGAIN {EGAIN:.2f}, 10 s). The datasheet full well is the manufacturer's listed value; check your camera's page. "
      "Typical extinction values are for a low-elevation site and vary night to night.</font>"),
]

def footer(c, d):
    c.saveState(); c.setFont("Arial", 8.5); c.setFillColor(colors.HexColor("#8a8f98"))
    c.drawString(0.8 * inch, 0.5 * inch, "Optimize Exposure for Photometry \u2014 Exposure, Full Well and Headroom")
    c.drawRightString(7.7 * inch, 0.5 * inch, f"Page {d.page}"); c.restoreState()

doc = SimpleDocTemplate(OUT, pagesize=letter, leftMargin=0.95 * inch, rightMargin=0.95 * inch,
                        topMargin=0.8 * inch, bottomMargin=0.8 * inch,
                        title="Exposure, Full Well and Headroom", author="ArtTrail")
doc.build(story, onFirstPage=footer, onLaterPages=footer)
print("wrote", OUT, f"| EGAIN {EGAIN} ADU_SCALE {ADU_SCALE} ADC_BITS {ADC_BITS} CEIL {CEIL_E:.0f} peak {peak_e:.0f} total {total_e:.0f}")
