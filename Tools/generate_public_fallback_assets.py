"""Generate ArisStudio's original UI art from geometry alone. Requires Pillow."""
from math import cos, sin, pi, exp
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

OUT = Path(__file__).resolve().parents[1] / "Public" / "Effect"
SS = 4
INK = "#22385B"
WHITE = "#FFFFFF"
SKY = "#51DBF0"
BLUE = "#368BEE"
GOLD = "#FFCA49"
CORAL = "#FF5E77"
LILAC = "#A28CFF"
MINT = "#56E8C3"


def cubic(start, *segments):
    """Sample chained cubic Beziers."""
    points = [start]
    for x1, y1, x2, y2, x3, y3 in segments:
        x0, y0 = points[-1]
        for i in range(1, 33):
            t = i / 32
            s = 1 - t
            points.append((s**3*x0 + 3*s*s*t*x1 + 3*s*t*t*x2 + t**3*x3,
                           s**3*y0 + 3*s*s*t*y1 + 3*s*t*t*y2 + t**3*y3))
    return points


def scaled(points):
    return [(round(x*SS), round(y*SS)) for x, y in points]


class Art:
    def __init__(self, width, height):
        self.size = width, height
        self.im = Image.new("RGBA", (width*SS, height*SS))
        self.draw = ImageDraw.Draw(self.im)

    def box(self, bounds, radius, fill, edge=None, width=1):
        self.draw.rounded_rectangle(tuple(round(x*SS) for x in bounds), round(radius*SS),
                                    fill, edge, round(width*SS))

    def dot(self, x, y, r, fill, edge=None, width=1):
        self.draw.ellipse(scaled([(x-r, y-r), (x+r, y+r)]), fill, edge, round(width*SS))

    def line(self, points, color, width):
        self.draw.line(scaled(points), color, round(width*SS), joint="curve")
        for x, y in points[0], points[-1]:
            self.dot(x, y, width/2, color)

    def stripe(self, points, color, width, outline=5, rim=4):
        self.line(points, WHITE, width+2*(outline+rim))
        self.line(points, INK, width+2*outline)
        self.line(points, color, width)

    def shape(self, points, color, outline=0, rim=0):
        loop = points + [points[0]]
        if rim:
            self.line(loop, WHITE, 2*(outline+rim))
        if outline:
            self.line(loop, INK, 2*outline)
        self.draw.polygon(scaled(points), color)

    def star(self, x, y, r, color, outline=0, rim=0):
        points = [(x+dx*r, y+dy*r) for dx, dy in
                  [(0, -1), (.23, -.26), (.85, 0), (.23, .26),
                   (0, 1), (-.23, .26), (-.85, 0), (-.23, -.26)]]
        self.shape(points, color, outline, rim)

    def save(self, name):
        dest = OUT / (name + ".png")
        dest.parent.mkdir(parents=True, exist_ok=True)
        self.im.resize(self.size, Image.Resampling.LANCZOS).save(dest, optimize=True)

    def icon(self, name):
        self.save("Emoticon/" + name)


def bubbles():
    for thought in (False, True):
        a = Art(272, 222)
        if thought:
            for x, y, r in [(222, 204, 11), (200, 177, 18)]:
                a.dot(x, y, r+4, WHITE)
                a.dot(x, y, r, WHITE, INK, 5)
            lobes = [(64, 92, 44), (106, 68, 48), (166, 68, 50),
                     (206, 94, 46), (169, 126, 46), (108, 126, 46)]
            for padding, color in ((12, WHITE), (7, INK), (0, WHITE)):
                for x, y, r in lobes:
                    a.dot(x, y, r+padding, color)
                a.box((68, 75, 199, 126), 0, color)
        else:
            body = cubic((87, 18), (35, 18, 12, 48, 12, 96), (12, 149, 46, 174, 93, 174))
            body += [(161, 174), (211, 207), (207, 168)]
            body += cubic((207, 168), (249, 157, 260, 126, 260, 96),
                          (260, 46, 227, 18, 181, 18))
            a.shape(body, WHITE, 7, 5)
            a.line(cubic((31, 112), (37, 148, 64, 157, 97, 157)), "#C5EBF5", 9)
        a.icon("Balloon_T" if thought else "Balloon_N")
    a = Art(40, 40)
    a.dot(20, 20, 17, INK)
    a.dot(15, 14, 4, SKY)
    a.icon("Idea")
    a = Art(148, 126)
    for i in range(6):
        t = i*pi/3
        def polar(r, s=0):
            return (74+sin(t)*r+cos(t)*s, 63-cos(t)*r+sin(t)*s)
        a.line([polar(0), polar(51)], BLUE, 11)
        a.line([polar(41, -13), polar(30), polar(41, 13)], BLUE, 9)
    a.dot(74, 63, 16, WHITE, SKY, 6)
    a.icon("Ice_M")
    a = Art(134, 120)
    heart = cubic((67, 108), (50, 98, 10, 68, 10, 40), (10, 7, 45, 2, 67, 28),
                  (90, 2, 124, 7, 124, 40), (124, 68, 84, 98, 67, 108))
    a.shape(heart, CORAL, 6)
    a.line(cubic((25, 43), (26, 32, 32, 26, 41, 27)), WHITE, 8)
    a.icon("Heart")
    a = Art(190, 105)
    for i in range(5):
        x = 16 + i*30
        a.line([(x, 84), (x+32, 22)], "#FC8A99" if i % 2 else CORAL, 21)
    a.icon("Shy")
    a = Art(166, 116)
    a.line(cubic((11, 74), (26, 15, 129, -5, 121, 62), (116, 110, 17, 116, 42, 50),
                 (63, -7, 164, 50, 133, 87), (108, 120, 43, 46, 78, 37),
                 (108, 31, 91, 98, 155, 47)), INK, 12)
    a.icon("Anxiety")
    a = Art(104, 126)
    a.box((32, 81, 72, 113), 10, SKY, INK, 6)
    a.line([(43, 119), (61, 119)], INK, 7)
    a.shape(cubic((36, 88), (36, 70, 15, 69, 15, 43), (15, -4, 89, -4, 89, 43),
                  (89, 69, 68, 70, 68, 88)), GOLD, 6)
    a.line([(40, 51), (52, 62), (64, 51)], "#CC711E", 7)
    a.line(cubic((28, 42), (29, 30, 37, 24, 44, 24)), WHITE, 7)
    a.icon("Bulb_1")
    a = Art(172, 116)
    for t in (-1.85, -1.15, -.64, .64, 1.15, 1.85):
        a.line([(86+r*sin(t), 65-r*cos(t)) for r in (54, 76)], "#FFAA29", 9)
    a.icon("Bulb_2")


def symbols():
    for pair in (True, False):
        a = Art(100, 176)
        x = 50
        a.shape([(26, 28), (37, 13), (65, 13), (74, 28), (61, 106), (39, 106)],
                GOLD if pair else CORAL, 7, 5)
        a.line([(41, 30), (43, 56)], WHITE, 7)
        a.dot(x, 143, 27, WHITE)
        a.dot(x, 143, 22, CORAL if pair else GOLD, INK, 7)
        a.icon("Exclamation" if pair else "ExclamationMark")
        a = Art(122, 176)
        a.stripe(cubic((27, 54), (29, 10, 96, 14, 96, 51), (96, 80, 59, 72, 59, 99)),
                 SKY if pair else LILAC, 25, 7, 5)
        a.line(cubic((25, 45), (27, 37, 33, 31, 42, 28)), WHITE, 6)
        a.dot(59, 143, 27, WHITE)
        a.dot(59, 143, 22, BLUE if pair else SKY, INK, 7)
        a.icon("Question" if pair else "QuestionMark")
    a = Art(134, 130)
    a.stripe([(29, 29), (104, 29), (29, 101), (105, 101)], SKY, 28, 6, 5)
    a.icon("Zzz")
    a = Art(158, 178)
    a.star(79, 89, 75, GOLD, 7, 5)
    a.star(79, 89, 35, WHITE)
    a.icon("Twinkle")
    a = Art(116, 56)
    a.shape([(19, 11), (103, 28), (19, 45), (11, 28)], GOLD, 6, 4)
    a.icon("Action")
    a = Art(112, 76)
    a.stripe(cubic((21, 55), (47, 54, 55, 43, 56, 21), (57, 43, 65, 54, 91, 55)),
             CORAL, 17, 5, 5)
    a.icon("Aggro")
    a = Art(42, 140)
    a.stripe([(21, 20), (21, 120)], LILAC, 17, 5, 4)
    a.icon("Sad")
    for tear in (True, False):
        for second in (False, True):
            a = Art(82, 124)
            tip = (20 if second else 62) if tear else 41
            a.shape(cubic((tip, 12), (tip, 44, 70, 54, 70, 82),
                          (70, 124, 12, 124, 12, 82), (12, 55, tip, 44, tip, 12)),
                    BLUE if tear else SKY, 6, 5)
            a.line(cubic((26, 79), (24, 89, 29, 94, 36, 97)), WHITE, 8)
            if second:
                a.im = a.im.resize(scaled([(66, 98)])[0], Image.Resampling.LANCZOS)
                a.size = 66, 98
            a.icon(("Tear" if tear else "Sweat") + ("_2" if second else "_1"))
    a = Art(174, 170)
    for x, y in [(42, 129), (128, 110)]:
        a.dot(x, y, 39, WHITE)
        a.dot(x, y, 34, MINT, INK, 7)
    a.shape([(57, 37), (150, 14), (150, 106), (136, 106),
             (136, 53), (72, 69), (72, 125), (57, 125)], MINT, 6, 4)
    for x, y in [(42, 129), (128, 110)]:
        a.dot(x, y, 26, MINT)
        a.dot(x-9, y-6, 6, WHITE)
    a.icon("Note")
    a = Art(196, 164)
    a.box((46, 5, 190, 99), 41, SKY, WHITE, 6)
    a.box((49, 8, 187, 96), 39, SKY, INK, 7)
    a.box((6, 41, 157, 139), 42, WHITE, INK, 7)
    a.shape([(33, 128), (28, 157), (76, 128)], INK)
    a.shape([(41, 125), (38, 144), (68, 125)], WHITE)
    for i in range(3):
        a.dot(48+i*33, 90, 10, INK)
    a.icon("Chat")
    a = Art(166, 152)
    for i in range(3):
        x = i*48 + 35
        y = 18 + (i % 2)*18
        a.stripe(cubic((x, y+96), (x+42, y+52, x-44, y+53, x, y)),
                 CORAL if i % 2 else "#FF965D", 18, 5, 4)
    a.icon("Steam")
    a = Art(196, 144)
    a.shape(cubic((182, 56), (132, 65, 130, 7, 86, 13),
                  (68, 14, 62, 26, 58, 36), (5, 22, -3, 100, 42, 105),
                  (59, 144, 111, 134, 119, 106), (149, 101, 149, 78, 182, 56)),
            "#D7F3FF", 7, 4)
    a.line(cubic((33, 77), (34, 91, 48, 94, 57, 93)), BLUE, 7)
    a.icon("Sigh")


def choices():
    # Corners and shadows stay inside the fixed nine-slice margins.
    for button in (True, False):
        a = Art(144, 108)
        a.box((8, 12, 136, 101), 10, (10, 27, 52, 145))
        a.im = a.im.filter(ImageFilter.GaussianBlur(SS*3))
        a.draw = ImageDraw.Draw(a.im)
        a.box((5, 4, 139, 97), 10, "#BADEEF" if button else "#BCD2E7")
        a.box((5, 3, 139, 92), 10, WHITE, "#DDF4FF", 2)
        a.save("Common_Btn_BG" if button else "Common_Bg_Raius5px_Shadow")
    a = Art(600, 208)
    a.box((1, 1, 12, 207), 5, "#45CAE4")
    for i in range(8):
        for j in range(3):
            x, y = 41+i*65+j*12, 39+j*67
            a.shape([(x-13, y), (x, y-14), (x+13, y), (x, y+14)],
                    (111, 206, 250, 145-i*18))
    a.save("Common_MailBox_NormalBg")
    a = Art(128, 60)
    a.box((1, 3, 127, 59), 27, "#DE9434")
    a.box((1, 1, 127, 56), 27, "#FFDE62", "#FFF6B5", 2)
    a.save("Common_AutoBg")
    a = Art(132, 132)
    a.dot(66, 66, 64, "#FFF9D5")
    a.dot(66, 66, 48, "#F7CE72")
    a.dot(66, 66, 32, "#FFF9D5")
    a.save("Common_AutoTimerBg")
    a = Art(96, 96)
    a.dot(48, 48, 48, None, WHITE, 16)
    a.save("Common_AutoTimer")
    a = Art(1100, 1500)
    a.shape([(160, 0), (1100, 0), (940, 1500), (0, 1500)], (23, 49, 80, 199))
    for i in range(-1, 38):
        for j in range(20):
            x, y = 177-i*4+j*46, 40*i
            a.dot(x, y, 2, (90, 168, 194, 83))
    for x in (148, 1088):
        a.line([(x, 0), (x-160, 1500)], SKY, 3)
    for x, y in [(160, 550), (955, 580), (138, 592), (907, 540)]:
        a.star(x, y, 16 if x % 2 else 10, MINT)
    a.save("Scenario_SelectionGroup_Deco")


def titles():
    a = Art(256, 256)
    a.box((13, 13, 243, 243), 26, None, (204, 245, 255, 196), 3)
    for x, dx in ((0, 1), (256, -1)):
        for y, dy in ((0, 1), (256, -1)):
            a.star(x+dx*27, y+dy*27, 19, WHITE)
            a.line([(x+dx*45, y+dy*7), (x+dx*76, y+dy*7)], SKY, 4)
            a.line([(x+dx*7, y+dy*45), (x+dx*7, y+dy*76)], SKY, 4)
            a.dot(x+dx*47, y+dy*47, 4, SKY)
    a.save("Scenario_Title_Frame")
    a = Art(512, 128)
    # A very thin core over a soft halo, stretched by the sweep animation.
    alpha = Image.new("L", a.im.size)
    u = [sin(pi*x/(a.im.width-1))**2 for x in range(a.im.width)]
    for y in range(a.im.height):
        v = abs(2*y/(a.im.height-1)-1)
        glow = 255*(.58*exp(-((v/.03)**2)) + .42*exp(-((v/.38)**2)))
        alpha.paste(Image.frombytes("L", (len(u), 1), bytes(round(glow*x) for x in u)), (0, y))
    a.im.paste(WHITE, (0, 0, *a.im.size))
    a.im.putalpha(alpha)
    a.save("FX_TEX_Gra_W_Line_01")
    a = Art(96, 96)
    a.shape([(9, 84), (44, 7), (91, 72)], WHITE)
    a.shape([(27, 70), (45, 30), (69, 64)], (207, 246, 255, 88))
    a.save("FX_TEX_Triangle_02")
    a = Art(512, 112)
    a.shape([(28, 6), (510, 6), (482, 106), (0, 106)], INK)
    a.shape([(35, 6), (48, 6), (20, 106), (7, 106)], MINT)
    a.star(456, 56, 21, SKY)
    a.save("Img_Growth_Effect_LabelBg")


def endings():
    a = Art(1280, 720)
    for i in range(135):
        a.box((i, i, 1280-i, 720-i), 0, None, (7, 19, 42, round(160*(1-i/135)**3)), 1)
    a.box((34, 34, 1246, 686), 14, None, (214, 243, 255, 145), 2)
    for x in (54, 1226):
        for y in (54, 666):
            a.star(x, y, 10, WHITE)
    a.save("Scenario_Frame_Black")
    # A circular seal. The lettering is constructed from strokes, with no font files.
    a = Art(512, 512)
    a.dot(256, 256, 245, (14, 43, 72, 205), WHITE, 11)
    a.dot(256, 256, 218, None, MINT, 6)
    for i in range(36):
        t = 2*pi*i/36
        if abs(cos(t)) < .84 and abs(sin(t)) < .94:
            a.dot(256+193*cos(t), 256+193*sin(t), 5, WHITE)
    a.line([(194, 111), (240, 147), (313, 82)], MINT, 24)
    a.box((25, 179, 487, 333), 23, WHITE)
    a.shape([(112, 202), (204, 202), (198, 226), (137, 226), (132, 247),
             (185, 247), (180, 270), (128, 270), (120, 310), (90, 310)], INK)
    a.shape([(235, 202), (265, 202), (243, 310), (213, 310)], INK)
    a.shape([(296, 202), (327, 202), (361, 265), (374, 202), (405, 202),
             (383, 310), (352, 310), (319, 248), (306, 310), (274, 310)], INK)
    for x in (62, 450):
        a.star(x, 256, 21, "#1DA7AB")
    for x in (197, 256, 315):
        a.star(x, 400 if x == 256 else 386, 38 if x == 256 else 20, MINT)
    a.save("Scenario_Complete")


if __name__ == "__main__":
    bubbles()
    symbols()
    choices()
    titles()
    endings()
