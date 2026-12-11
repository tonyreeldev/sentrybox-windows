import sys, os
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer
d = sys.argv[1]
plan = {"PublicSans.ttf": [(400, "Regular"), (500, "Medium"), (600, "SemiBold")],
        "Outfit.ttf": [(500, "Medium"), (600, "SemiBold")],
        "FiraCode.ttf": [(400, "Regular"), (600, "SemiBold")]}
for src, weights in plan.items():
    for w, style in weights:
        f = instancer.instantiateVariableFont(TTFont(os.path.join(d, src)), {"wght": w}, updateFontNames=True)
        f["OS/2"].usWeightClass = w
        out = os.path.join(d, src.replace(".ttf", f"-{style}.ttf"))
        f.save(out)
        fam = f["name"].getDebugName(1); sub = f["name"].getDebugName(2); typo = f["name"].getDebugName(16)
        print(os.path.basename(out), "|", fam, "|", sub, "|", typo)
    os.remove(os.path.join(d, src))
import sys, glob, os
from fontTools.ttLib import TTFont
base = {"PublicSans": "Public Sans", "Outfit": "Outfit", "FiraCode": "Fira Code"}
for p in glob.glob(os.path.join(sys.argv[1], "*-*.ttf")):
    key, style = os.path.basename(p)[:-4].split("-")
    f = TTFont(p); n = f["name"]
    for rec in list(n.names):
        if rec.nameID in (1, 16): n.setName(base[key], rec.nameID, rec.platformID, rec.platEncID, rec.langID)
        if rec.nameID in (2, 17): n.setName(style, rec.nameID, rec.platformID, rec.platEncID, rec.langID)
    f.save(p); print(os.path.basename(p), n.getDebugName(1), n.getDebugName(2), f["OS/2"].usWeightClass)
