"""Generate physical NUM21 geometry from local lamp data. No firmware execution."""
from pathlib import Path
import math
import re

PROJECT = Path(__file__).resolve().parents[1]

def prepare_geometry(build):
    output = Path(build) / "geometry"
    output.mkdir(parents=True, exist_ok=True)
    sources = []

    def read(path):
        return path.read_text(encoding="utf-8-sig")

    def write(name, text, source=False):
        path = output / name
        path.write_text(text, encoding="utf-8")
        if source:
            sources.append(path)

    lamp = read(PROJECT / "source/firmware/numpad/lamp_num.c")
    match = re.search(r"num_lamp_positions\[21\]\s*=\s*\{(.*?)\};", lamp, re.S)
    if match is None:
        raise RuntimeError("NUM21 physical lamp centres missing")
    points = [(int(x), int(y)) for x, y in re.findall(r"\{(\d+),(\d+),[^}]+\}", match.group(1))]
    if len(points) != 21:
        raise RuntimeError("NUM21 requires exactly21 real lamp centres")
    points = [((x+50)//100, (y+50)//100) for x, y in points]
    rows = [0,0,0,0,1,1,1,1,2,2,2,2,3,3,3,4,4,4,4,5,5]
    columns = [0,1,2,3,0,1,2,3,0,1,2,3,0,1,2,0,1,2,3,0,2]
    write("num_medved_geometry.h", '#include "medved.h"\nextern const md_rgb_geometry num_medved_geometry;\n')
    write("medved_num_geometry.c", '#include "num_medved_geometry.h"\n/* Existing physical centres in100um units; explicit NUM logical key groups. */\nconst md_rgb_geometry num_medved_geometry={\n.points={' + ",".join("{%d,%d}" % point for point in points) + '},\n.map_id=0x4e520001u,.target=MD_NUM,.count=21,\n.rows={' + ",".join(map(str,rows)) + '},\n.columns={' + ",".join(map(str,columns)) + '},.axes_valid=true};\n', True)
    distances = [(math.isqrt((x-xx)**2+(y-yy)**2)+8)//16 for i,(x,y) in enumerate(points) for xx,yy in points[i+1:]]
    if any(value > 255 for value in distances):
        raise RuntimeError("NUM21 reactive distance exceeds byte table")
    pulse = []
    for age in range(181):
        n, span = (age,32) if age <= 32 else (180-age,148)
        denominator = span**3
        pulse.append((255*n*n*(3*span-2*n)+denominator//2)//denominator)
    write("reactive_distances.h", f"enum {{ REACTIVE_MAX_DISTANCE = {max(distances)} }};\n"
          "static const uint8_t reactive_distances[210]={" + ",".join(map(str,distances)) + "};\n"
          "static const uint8_t reactive_pulse[181]={" + ",".join(map(str,pulse)) + "};\n")
    return tuple(sources), (output, PROJECT / "source/firmware/medved")
