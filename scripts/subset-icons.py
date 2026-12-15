import sys
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer
from fontTools import subset
src, cpfile, out, csout = sys.argv[1:5]
names = ["terminal","dns","computer","add","folder_open","search","key","lock","upload_file","filter_list","more_vert",
 "close","edit","delete","refresh","desktop_windows","tv","shield","verified_user","gpp_maybe","keyboard_arrow_down",
 "check","error","sync","link","content_copy","person","lan","visibility","folder_shared","cloud_off","bolt","star","tune","content_paste","fullscreen","screen_share",
 "folder","description","settings","code","data_object","article","inventory_2","image","history","draft","arrow_back","arrow_forward","arrow_upward","home","upload","download","create_new_folder","note_add","drive_file_rename_outline","save","difference","restore","undo","open_in_new","picture_in_picture","login",
 "airwave","pause_circle","play_circle","warning","notifications","check_circle","chevron_right","expand_more","keyboard","update"]
cps = {}
for line in open(cpfile, encoding="utf-8"):
    n, c = line.split()
    cps[n] = int(c, 16)
missing = [n for n in names if n not in cps]
assert not missing, missing
font = TTFont(src)
font = instancer.instantiateVariableFont(font, {"FILL": 0, "GRAD": 0, "opsz": 20, "wght": 400})
opts = subset.Options(); opts.layout_features = []; opts.notdef_outline = True
s = subset.Subsetter(opts); s.populate(unicodes=[cps[n] for n in names]); s.subset(font)
font.save(out)
with open(csout, "w", encoding="utf-8") as f:
    f.write("namespace SentryBox.App;\n\n/// <summary>Íconos de Material Symbols Outlined (subconjunto en Assets/Fonts; generado con scripts/subset-icons.py).</summary>\npublic static class Icons\n{\n")
    for n in names:
        prop = "".join(p.capitalize() for p in n.split("_"))
        f.write(f'    public const string {prop} = "\\u{cps[n]:04X}";\n')
    f.write("}\n")
print("ok")
