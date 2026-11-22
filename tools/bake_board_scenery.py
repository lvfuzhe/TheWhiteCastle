"""Bake the main board's illustrated figures for the Unity relief mesh.

Run with Pillow, numpy, scipy and scikit-image. The baked atlas ships in the player.
Coordinates are in pixels from the top-left of the 2250 x 1150 printed board.
"""
import json
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage as ndi
from scipy.spatial import cKDTree
from skimage.restoration import inpaint_biharmonic
from skimage.segmentation import watershed

ROOT = Path(__file__).resolve().parents[1] / "assets/Resources"
board = np.asarray(Image.open(ROOT / "Bga/original/img/twc-main-board.jpg").convert("RGB"))
height, width = board.shape[:2]
assert (width, height) == (2250, 1150)
figures = []


def outline(kind, points, wing_down=False):
    points = np.array(points).reshape(-1, 2)
    x, y = points.min(axis=0) - 4
    right, bottom = np.minimum(points.max(axis=0) + 5, [width, height])
    shape = Image.new("L", (right-x, bottom-y))
    ImageDraw.Draw(shape).polygon([tuple(p) for p in points-[x, y]], fill=255)
    rough = np.asarray(shape) > 0
    crop = board[y:bottom, x:right]
    # Snap the traced silhouette to nearby ink edges. Keep fine beaks and feet
    # within one pixel of the tracing on the smallest illustrations.
    distance = ndi.distance_transform_edt(rough) - ndi.distance_transform_edt(~rough)
    radius = max(1.5, min(4.5, rough.shape[0] / 18))
    seeds = np.zeros(rough.shape, np.int32)
    seeds[distance < -radius] = 1
    seeds[distance > radius] = 2
    # Sample the surrounding paint, including the sky between feathers and the
    # floor between legs. Seed matching pixels as background even inside a trace.
    yy, xx = np.indices(rough.shape)
    features = np.dstack([crop.astype(float), xx * .7, yy * .7])
    outside = distance < -1.5
    similarity = cKDTree(features[outside]).query(features.reshape(-1, 5))[0].reshape(rough.shape)
    seeds[(similarity < 13) & (distance < max(radius*2, rough.shape[1]*.18))] = 1
    edges = np.max([ndi.gaussian_gradient_magnitude(ch.astype(float), .65)
                    for ch in crop.transpose(2, 0, 1)], axis=0)
    mask = watershed(edges, seeds) == 2
    if not np.any(seeds == 2):
        mask = rough.copy()
    # Very fine legs and crests can be narrower than the edge search.
    mask |= rough & (similarity > 18) & (ndi.maximum_filter(distance, size=5) < radius + 1)
    figures.append((kind, int(x), int(y), mask, wing_down))


def person(x, y, w, h):
    # head, shoulders, sleeves and the two sides of the hem
    pts = [(0.44,.01),(.61,.01),(.66,.16),(.77,.26),(.93,.55),(.85,.67),
           (.88,.96),(.62,.99),(.44,.94),(.22,.99),(.09,.94),(.19,.67),
           (.04,.60),(.16,.34),(.36,.21),(.39,.13)]
    outline("person", [(round(x+a*w), round(y+b*h)) for a,b in pts])


# Kneeling courtiers, back row first so overlapping sleeves retain their order.
outline("person", [1346,373,1356,357,1369,356,1374,369,1368,379,1378,405,1382,432,1366,438,1341,422,1332,401])
outline("person", [1390,437,1388,424,1398,391,1407,382,1422,378,1423,361,1434,360,1439,375,1439,380,1455,385,1468,411,1473,438,1441,443,1416,444])
outline("person", [1478,438,1478,421,1490,393,1501,383,1500,374,1508,363,1516,371,1516,383,1534,397,1535,424,1519,441])
outline("person", [1519,443,1525,418,1533,401,1537,393,1534,380,1542,370,1551,384,1547,394,1553,402,1553,454,1530,453])
outline("person", [1285,454,1293,447,1297,423,1306,414,1313,407,1317,394,1329,388,1337,397,1335,407,1347,415,1358,430,1374,443,1378,452,1356,455])
outline("person", [1212, 630, 1228, 628, 1235, 623, 1240, 613, 1236, 607, 1234, 597, 1242, 590, 1251, 592, 1254, 602, 1267, 610, 1275, 623, 1282, 636, 1278, 647, 1273, 643, 1279, 669, 1267, 667, 1274, 688, 1269, 692, 1261, 687, 1251, 691, 1244, 680, 1240, 653, 1242, 634, 1234, 645, 1229, 645, 1231, 634, 1212, 636])
outline("person", [1699, 605, 1714, 607, 1717, 618, 1726, 613, 1731, 608, 1727, 597, 1729, 587, 1737, 584, 1743, 592, 1741, 600, 1751, 607, 1764, 621, 1767, 633, 1758, 643, 1776, 683, 1773, 684, 1755, 652, 1759, 685, 1754, 692, 1724, 692, 1723, 684, 1727, 648, 1726, 636, 1716, 638, 1713, 624, 1709, 614, 1699, 612])
outline("person", [1108, 883, 1122, 886, 1132, 871, 1141, 865, 1143, 855, 1155, 852, 1158, 858, 1154, 865, 1165, 865, 1188, 879, 1185, 887, 1180, 888, 1187, 902, 1183, 904, 1170, 887, 1183, 925, 1171, 928, 1170, 938, 1161, 939, 1166, 928, 1152, 928, 1155, 902, 1142, 926, 1140, 935, 1133, 938, 1128, 937, 1136, 930, 1137, 922, 1135, 919, 1147, 891, 1139, 878, 1126, 895, 1110, 889])
outline("person", [1603, 881, 1608, 864, 1614, 861, 1611, 873, 1620, 870, 1624, 866, 1621, 859, 1621, 852, 1628, 851, 1636, 856, 1640, 864, 1650, 864, 1658, 873, 1664, 883, 1665, 892, 1673, 909, 1673, 927, 1669, 929, 1675, 935, 1672, 939, 1666, 937, 1662, 929, 1655, 927, 1647, 915, 1641, 926, 1632, 927, 1632, 935, 1623, 939, 1622, 934, 1628, 927, 1621, 922, 1623, 906, 1626, 898, 1618, 896, 1620, 885, 1611, 881, 1608, 884])
outline("person", [2108, 864, 2111, 861, 2118, 871, 2124, 870, 2130, 864, 2134, 861, 2128, 855, 2127, 847, 2133, 840, 2139, 845, 2140, 850, 2149, 855, 2160, 872, 2164, 888, 2161, 901, 2156, 902, 2159, 928, 2153, 932, 2154, 940, 2148, 941, 2145, 934, 2140, 939, 2135, 935, 2135, 930, 2132, 929, 2134, 896, 2136, 879, 2127, 885, 2118, 888, 2116, 876])
# Standing figures, including the ones visible in temporarily empty rooms.
for bounds in [(1092,583,69,111),(1588,579,69,114),
               (995,829,65,111),(1489,832,57,107),
               (1993,828,51,111),
               (902,1070,32,61),(957,1059,33,32),(1445,1082,27,60),
               (1556,1091,32,59),(1582,1081,29,56),
               (1761,352,25,38),(1785,362,27,35),(2048,337,33,29),(2083,345,30,26),
               (1937,570,35,34),(1966,554,28,36),(1988,580,25,31),(2035,531,32,39),
               (2083,546,34,35),(2108,574,31,32),
               (119,249,17,30),(206,254,28,40),(262,243,25,35),(331,235,22,29),
               (158,560,26,44),(248,560,32,40),(329,580,20,26),(376,561,27,38),
               (173,878,29,43),(296,876,18,31),(379,891,22,32)]:
    person(*bounds)
outline("horse", [2004,317,2010,313,2014,305,2013,300,2019,298,2023,304,2027,308,2033,300,2032,318,2027,323,2024,338,2019,335,2018,326,2014,336,2010,330,2009,325,2003,323])
outline("horse", [2150,371,2153,354,2160,359,2165,359,2168,352,2175,354,2177,364,2187,367,2194,374,2186,378,2184,386,2178,385,2175,377,2163,377,2155,389,2152,387,2157,374])
outline("heron", [368,198,372,184,381,164,386,153,374,156,377,147,389,140,380,142,387,132,379,130,374,108,373,78,376,56,383,37,391,24,393,39,401,18,403,33,416,16,411,36,420,24,412,51,422,43,415,67,414,95,420,114,429,121,439,113,445,98,450,85,431,86,428,82,448,82,461,80,483,78,470,85,457,90,451,113,445,131,435,139,416,148,401,153,388,174,382,197,379,197,382,181,392,157,385,166,374,193])
# Give each flock member its own shoulder line. Downturned wings fold upward.
for x,y,w,h,down in [(609,50,50,32,True),(669,65,42,40,True),(882,39,49,50,False),
                     (1046,40,39,33,False),(1092,43,52,40,False),(1417,38,51,48,False),
                     (1814,37,40,29,False),(1870,54,38,21,True),(1961,6,23,20,False),
                     (1987,15,23,15,True),(2059,10,23,18,False)]:
    pts = ([(0,.29),(.32,.16),(.44,.05),(.68,.06),(.97,.16),(.72,.23),(.67,.37),
            (.79,.91),(.62,.98),(.45,.63),(.36,.35),(.09,.36)] if down else
           [(0,.84),(.24,.71),(.39,.64),(.33,.03),(.49,.15),(.66,.51),(.63,.66),
            (.95,.53),(.99,.60),(.76,.73),(.52,.79),(.30,.8),(.07,.96)])
    outline("heron", [(round(x+a*w),round(y+b*h)) for a,b in pts], down)


def bake():
    erase = np.zeros((height, width), bool)
    foregrounds = []
    # Visible pixels at a shared silhouette belong to the frontmost figure.
    for _, x, y, mask, _ in reversed(figures):
        h, w = mask.shape
        occupied = erase[y:y+h, x:x+w]
        foregrounds.append(mask & ~occupied)
        occupied |= mask
    foregrounds.reverse()
    clean = board.copy()
    for sl in ndi.find_objects(ndi.label(ndi.binary_dilation(erase, iterations=4))[0]):
        holes = erase[sl]
        clean[sl] = np.rint(255 * inpaint_biharmonic(board[sl], holes, channel_axis=-1)).astype(np.uint8)

    atlas = Image.new("RGBA", (1024, 1024))
    cursor_x, cursor_y, row_h = 2, 2, 0
    records = []
    for (kind, x, y, mask, down), shown in zip(figures, foregrounds):
        h, w = mask.shape
        if cursor_x + w*2+8 > atlas.width:
            cursor_x, cursor_y, row_h = 2, cursor_y+row_h+4, 0
        assert cursor_y+h < atlas.height
        crop = board[y:y+h, x:x+w]
        nearest = ndi.distance_transform_edt(~shown, return_distances=False, return_indices=True)
        subject = Image.fromarray(crop[tuple(nearest)]).convert("RGBA")
        subject.putalpha(Image.fromarray(shown.astype(np.uint8)*255))
        # Only overpaint the holes. Transparent margins around plates cannot
        # introduce visible rectangular seams when the table is rotated.
        plate = Image.fromarray(clean[y:y+h, x:x+w]).convert("RGBA")
        plate.putalpha(Image.fromarray(erase[y:y+h, x:x+w].astype(np.uint8)*255))
        atlas.paste(plate, (cursor_x, cursor_y))
        atlas.paste(subject, (cursor_x+w+4, cursor_y))
        records.append(dict(kind=kind, x=x,y=y,w=w,h=h, ax=cursor_x,ay=cursor_y,down=down))
        row_h = max(h,row_h)
        cursor_x += w*2+8
    output = ROOT / "BoardScenery"
    atlas.save(output/"Figures.png", optimize=True)
    (output/"Layout.json").write_text(json.dumps(dict(figures=records), indent=1)+"\n")


if __name__ == "__main__":
    bake()
