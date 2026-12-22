"""60 Hz player regressions. Build a disposable instrumented project, never patch the source player.

Requires Pillow, ffmpeg, ffprobe, and the project Unity editor. Pass --out with a new
scratch directory, --editor with Unity.exe, --player with the clean build directory,
--spine with the aris_spr asset folder, and --fixture with Data and Extra (testcard red/green, cyan.png, SC11000_01,
Theme_01.ogg, BG_SchoolRooftop2.jpg, UI_Stamp_ST_01.wav and UI_Button_Carrier_Click.wav). No fixture is redistributed.
"""
import argparse
import array
import json
import math
import csv
import hashlib
import wave
from pathlib import Path
import re
import shutil
import subprocess

PROJECT = Path(__file__).resolve().parents[2]


def probes(project):
    def inject(file, anchor, code, before=True):
        path = project / "Assets/ArisStudio" / (file + ".cs")
        src = path.read_text(encoding="utf-8")
        assert src.count(anchor) == 1, (file, anchor)
        path.write_text(src.replace(anchor, code + anchor if before else anchor + code), encoding="utf-8")

    inject("VideoExportController", "                    CaptureCurrentFrame();", """
                    var testKey = System.IO.Path.GetFileNameWithoutExtension(config.scriptPath);
                    mainControl.TraceRegression(frameCount, testKey);
                    if (frameCount == 60 && System.IO.Path.GetFileName(config.scriptPath).StartsWith("skip-"))
                    {
                        mainControl.SkipToScenarioEnd();
                        mainControl.TraceRegression(-1, testKey);
                    }
""")
    inject("VideoExportController", "                var faststartArg = isMp4OrMov", """
                File.Copy(tempWavPath, Path.ChangeExtension(target, ".wav"), true);
""")
    inject("MainControl", "        private SprFactory sprFactory;", """
        internal void TraceRegression(int f, string key)
        {
            if (f == 60 && key.StartsWith("skip-")) soundFactory.PlayUiClickSfx();
            if (key == "replay" && (f == 10 || f == 20))
            {
                var command = f == 10 ? "s a ar" : "s a al";
                ReplaySpriteCommand("s a move f5", CommandTokenizer.SplitValues("s a move f5"), false, false, null);
                ReplaySpriteCommand(command, CommandTokenizer.SplitValues(command), false, false, null);
            }
            if (key == "deferred") sprFactory.TraceDeferred(f);
            if (key == "dialogue" && f == 5)
            {
                Debug.Log($"[DialogueFonts] name={textArea.tName.font.name} club={textArea.tGroup.font.name} body={textArea.tContent.font.name} place={label.labelText.font.name}");
            }
            Debug.Log($"[Probe] frame={f} {cameraController.Probe} {imageFactory.Probe} {bgSprFactory.Probe} {sprFactory.Probe} {soundFactory.bgm.Probe} {soundFactory.se.Probe}");
        }
""")
    inject("ScreenEffect/CameraController", "        private RectTransform bgPivot;", """
        internal string Probe => $"zoom={backgroundZoom:F6} x={backgroundPosition.x:F4} y={backgroundPosition.y:F4} cam={currentZoom:F5} shake={imageFactory.bgShake.transform.localPosition.x:F6} outer={bgPivot.localScale.x:F6} inner={bgScale.localScale.x:F6}";
""")
    inject("Image/ImageFactory", "        private string primaryCoverId;", """
        internal string Probe => $"extra={activeCovers.Count} cover={coverImage.gameObject.activeSelf} cx={coverImage.rectTransform.anchoredPosition.x:F2} cs={coverImage.rectTransform.localScale.x:F2}";
""")
    inject("Image/BgSprFactory", "        private Vector2 bgTransformOffset", """
        internal string Probe
        {
            get
            {
                var shown = bgSprList.TryGetValue("light", out var light) && light.gameObject.activeInHierarchy;
                var value = $"light={shown} spineX={bgTransformOffset.x:F6} spineZoom={bgTransformScaleMul:F6}";
                if (activeL2dId == null || !TryGetEntry(activeL2dId, out var e)) return value;
                var state = e.skeletonAnimation.AnimationState;
                return value + $" base={state.GetCurrent(0)?.Animation?.Name} overlay={state.GetCurrent(1)?.Animation?.Name} owned={e.interactionOverlays.Count}";
            }
        }
""")
    inject("Spr/CharState", "        private Color displayColor", "        internal float Probe => displayColor.r;\n")
    inject("Spr/SprState", "        private Color displayColor",
           "        internal float Probe => isSpr ? displayColor.r : cs.Probe;\n")
    inject("Spr/SprFactory", "        private static readonly bool TraceQueues", """
        // Hold an already loaded fixture for deterministic IO completion order.
        private GameObject held;
        internal void TraceDeferred(int f)
        {
            if (f == 5)
            {
                held = ssList["b"];
                ssList.Remove("b");
                loading.Add("b", new PortraitLoad());
            }
            if (f == 70)
            {
                var request = loading["b"];
                loading.Remove("b");
                ssList.Add("b", held);
                foreach (var command in request.Commands) command(held);
            }
        }
        internal string Probe
        {
            get
            {
                var text = "";
                foreach (var kv in ssList)
                {
                    var id = kv.Key;
                    var go = kv.Value;
                    var renderer = (Renderer)go.GetComponent<SpriteRenderer>() ?? go.GetComponent<MeshRenderer>();
                    var tint = go.GetComponent<SprState>().Probe;
                    controllerTargets.TryGetValue(id, out var target);
                    var move = go.GetComponent<SprMove>();
                    text += $" {id}RenderedScale={go.transform.parent.localScale.x:F6} {id}RenderedY={go.transform.parent.localPosition.y:F6}";
                    text += $" {id}Z={go.transform.parent.localPosition.z:F5} {id}={go.activeInHierarchy} {id}Tint={tint:F6} {id}Slot={target} {id}Q={renderer?.sharedMaterial?.renderQueue} {id}X={move.GetX():F5} {id}SlotY={move.SlotOffsetY:F5} {id}Scale={move.SlotScale:F5} {id}Action={go.GetComponent<SprAnimation>().HasActiveTransition}";
                }
                return text;
            }
        }
""")
    inject("Sound/OfflineAudioMixer", "        private static float bgmTargetGain;", "        internal static float Probe => bgmTargetGain;\n")
    inject("Sound/Bgm", "        public float CurrentVolume =>", """
        internal string Probe => $"vol={logicalVolume:F6} gain={TrackGain:F6} fade={fadeScale:F6} real={ActiveSource.volume:F6} offline={OfflineAudioMixer.Probe:F6}";
""")
    inject("Sound/SoundEffect", "        private class SeChannel", """
        internal string Probe => $"loops={channels.FindAll(ch => ch.activeId != null && ch.source.loop).Count} old={channels.Exists(ch => ch.activeId == "old")} fresh={channels.Exists(ch => ch.activeId == "fresh")} ui={channels.Exists(ch => ch.activeId != null && ch.isUiSound)}";
""")
    inject("End", "                // Top & bottom black bars close completely; followed by 0.50s pure black hold", """
                if (renderedFrames >= 67 && renderedFrames <= 97)
                    Debug.Log($"[Stamp] frame={VideoExportController.FrameNumber} local={renderedFrames} after={afterimage?.gameObject.activeSelf} audio={stampSfxPlayed}");
""")


def build(out, editor):
    project = out / "test-project"
    for folder in ("Assets", "Packages", "ProjectSettings"):
        shutil.copytree(PROJECT / folder, project / folder, dirs_exist_ok=True)
    probes(project)
    exe = out / "test-build/ArisStudio.exe"
    exe.parent.mkdir(exist_ok=True)
    subprocess.run([editor, "-batchmode", "-nographics", "-quit", "-projectPath", project,
                    "-buildWindows64Player", exe, "-logFile", out / "test-build.log"], check=True,
                   creationflags=subprocess.CREATE_NO_WINDOW)
    log = (out / "test-build.log").read_text(encoding="utf-8", errors="replace")
    assert not re.search(r"error CS\d+|Script .* is missing|missing script", log, re.I)
    return exe

CASES = {
    "back-height": """load spr a aris_spr
load end
s a showD b1
wait 0.5
s a hideD
s a show
wait 1
s a ar b2
wait 1
s a hideD
s a showD
wait 0.5
s a move b3 0.6s
wait 1
s a slot b3
wait 0.5
s a dr
wait 1
s a showD
wait 0.5
s a slot f3
wait 0.5
s a move b1 0s
wait 0.5
s a hideD
s a showD
wait 0.5
s a slot b2
wait 0.5
s a hideD
wait 0.5
s back move b3 0s
s a showD
wait 0.5
s a hideD
s a showD
wait 0.5
s a close
wait 0.5
s a back
s a slot f3
wait 0.5
s a close
wait 0.5
s a back
s a y -2
s a move b1 0.6s
wait 1
s a slot b1
wait 0.5
s a movex b2 0.6s
wait 1
s a dr
wait 1
s a showD
wait 0.5
""",
    # Reverse declaration order. Equal Z and Q must use the first entrance,
    # even after a hideD and a later entrance at the same world position.
    "layers": """load spr b aris_spr
load spr a aris_spr
load end
s a showD b2
s b showD f3
wait 0.5
s a z 0.25
s a pos b2
wait 0.5
s a z 100
wait 0.5
s a hide
wait 1
s a showD f1
s a x 0
wait 0.5
s a hideD
s a showD f1
s a x 0
wait 0.5
s a z 0
s b z -0.125
wait 0.5
s b z 0
wait 0.5
s a slot b2
s a z 0.25
s back hideD
s a showD b2
wait 0.5
s all hideD
s b showD f3
s a showD b2
wait 0.5
s b z 0.5
spr hideD front
s b showD f3
wait 0.5
""",
    "portraits": """load spr a testcard
load spr b testcard
load bg roof BG_SchoolRooftop2.jpg
load end
bg set roof 0
s a show f2
s a state red
s a silhouette on
s b show f4
s b state green
s b hl 0.41
wait 1
s a silhouette off
s b hideD
s b slot f2
wait 0.5
s b showD
wait 0.5
beat:
  s a jump
  spr hideD all
  s a showD f2
end beat
wait 0.5
beat:
  s a jump
  s b showD f2
  s a showD f2
end beat
wait 0.5
s a falldownLAuto
wait 0.2
beat:
  s a jump
  s a showD f2
end beat
wait 2
s a slot b1
wait 0.3
s a pos f5
s a move f4
wait 0.7
s a ar
wait 0.7
s a hideD
s a showD
wait 0.3
s b showD b1
wait 0.5
s b hide
wait 1
end finish "Check"
""",
    "camera": """load bg roof BG_SchoolRooftop2.jpg
load cover box cyan.png
load spinebg light SC11000_01
load end
bg set roof 0
#zmc;instant;0,0;3160
wait 0.2
bg shakeX 0 0 0
wait 0.8
#zmlt;instant;-1580,777;1896
wait 0.5
#zmc;instant;0,0;1896
bg shakeX 0 0 0
wait 0.8
bg spine show light
wait 0.2
bg shakeX 0 0 0
wait 0.8
#zmc;move;100,20;3160;1000
wait 0.25
#zmc;move;200,40;1896;500
wait 0.75
cam zoom 1.1 0
beat:
  cover addD box -200 0 0.4
  wait 0.5
end beat
cover showD box
cover pos box 300 0
cover scale box 0.5 0
wait 0.5
cover hideD box
wait 0.3
cover showD box
cover addD box -300 0 0.5
wait 0.5
cover hideD box
wait 0.3
end continue
""",
    "memory": """load l2d test SC11000_01 bgm=Theme_01.ogg
load end
bgm 1
bgm vol 0.5
wait 1.2
l2d show test nointro novoice withbgm
wait 0.25
bgm play
wait 0.75
l2d anim test Start_Idle_01 loop 1
wait 0.5
l2d idle test
wait 1.5
bgm vol 0
l2d show test nointro novoice withbgm
wait 1.2
l2d hide test restorebgm
wait 1
end continue
""",
    "memory-exit": """load l2d test SC11000_01 bgm=Theme_01.ogg
load end
bgm 1
bgm vol 0.005
wait 1.2
l2d show test nointro novoice withbgm
wait 1.2
l2d hide test restorebgm
wait 0.15
bgm play
wait 1
end continue
""",
    "reshow": """load spr a testcard
load end
s a showD f2
s a state red
wait 0.2
s a falldownLAuto
wait 0.25
s a showD f2
wait 2
beat:
  s a showD f2
  s a jump
  spr hideD front
  s a showD b1
end beat
wait 0.5
end continue
""",
    "deferred": """load spr a testcard
load spr b testcard
load end
s a showD f2
s a state red
wait 0.25
s b slot f2
wait 0.25
s b showD
wait 0.25
s b slot b1
s a showD f2
wait 1
end continue
""",
    "replay": """load spr a testcard
load end
s a showD b1
s a state red
s a pos f4
wait 0.7
end continue
""",
    "dialogue": """load bg roof BG_SchoolRooftop2.jpg
load end
bg set roof 0
#zmc;instant;10,15;1896
txt "A" "" "First."
txt "B" "" "Second."
wait 0.3
beat:
  bg set roof 0
  wait 0.5
end beat
end continue
""",
    "anchors": """load bg roof BG_SchoolRooftop2.jpg
load end
bg set roof 0
#zmlb;instant;-1580,-777;1896
wait 0.25
#zmrt;instant;1580,777;1896
wait 0.25
#zmrb;instant;1580,-777;1896
wait 0.25
zmc reset 0
wait 0.25
cam zoom 1.1 0
beat:
  #zmc;instant;10,15;1896
  wait 0.5
end beat
beat:
  transition fade 0.5 0.5
  bg set roof 0
end beat
wait 0.5
end continue
""",
    "control": """load end
bgm 1
bgm vol 0.5
wait 3.2
end continue
""",
}
CASES["spine"] = """load spr a aris_spr
load spr b aris_spr
load bg roof BG_SchoolRooftop2.jpg
load end
bg set roof 0
s a show f2
s a silhouette on
s b show f4
s b hl 0.41
wait 1
s a silhouette off
s b hide
wait 1
end continue
"""
for branch in ("target", "end"):
    CASES["skip-" + branch] = """load se old UI_Stamp_ST_01.wav
load se fresh UI_Button_Carrier_Click.wav
load end
se play old loop
wait 3
""" + ("target skip\nse play fresh loop\nwait 0.8\nse stop fresh\n" if branch == "target" else "") + 'end finish "Skip"\n'


def render(player, out, key, clean=False):
    dest = out / ("clean" if clean else "observed")
    dest.mkdir(exist_ok=True)
    path = dest / (key + ".txt")
    path.write_text(CASES[key], encoding="utf-8")
    status = dest / (key + "-status.json")
    log = path.with_suffix(".log")
    config = path.with_suffix(".json")
    config.write_text(json.dumps(dict(scriptPath=str(path), outputPath=str(path.with_suffix(".mp4")),
        statusPath=str(status), ffmpegPath=shutil.which("ffmpeg"), width=960, height=540, fps=60,
        crf=15, preset="ultrafast", autoSeconds=0.3, tailSeconds=1, maxDurationSeconds=35)), encoding="utf-8")
    subprocess.run([player, "-screen-width", "960", "-screen-height", "540", "-screen-fullscreen", "0",
                    "--trace-portrait-queues", "--export-config", config, "-logFile", log],
                   cwd=player.parent, check=True, timeout=120, creationflags=subprocess.CREATE_NO_WINDOW)
    assert json.loads(status.read_text(encoding="utf-8"))["phase"] == "done"
    text = log.read_text(encoding="utf-8", errors="replace")
    assert not re.search(r"Exception|error CS|missing script|Unknown command|Export failed", text, re.I), log
    print(dest.name, key, "OK", flush=True)


def stage(build_dir, fixture, dest, spine=None):
    for folder in ("Data", "Extra"):
        if not (dest / folder).exists():
            shutil.copytree(fixture / folder, dest / folder)
    if spine:
        folder = dest / "Data/Spr"
        folder.mkdir(exist_ok=True)
        for ext in ("atlas", "skel", "png"):
            shutil.copy2(spine / ("aris_spr." + ext), folder)
    shutil.copytree(build_dir, dest, dirs_exist_ok=True)
    return dest / "ArisStudio.exe"


CLEAN = ("portraits", "camera", "memory", "memory-exit", "control", "reshow", "anchors", "spine", "dialogue")


def read_frames(folder, key):
    log = (folder / (key + ".log")).read_text(encoding="utf-8", errors="replace")
    groups = {"Probe": {}, "Stamp": {}}
    for name, fields in re.findall(r"^\[(Probe|Stamp)\] (.*)$", log, re.M):
        row = dict(re.findall(r"(\w+)=(\S*)", fields))
        index = int(row.get("local", row["frame"]))
        assert index not in groups[name], (name, key, index)
        groups[name][index] = row
    status = json.loads((folder / (key + "-status.json")).read_text(encoding="utf-8"))
    assert status["phase"] == "done"
    assert {i for i in groups["Probe"] if i >= 0} == set(range(status["frame"])), key
    assert not re.search("exception|missing script|unknown command|export failed|error CS", log, re.I)
    return groups["Probe"], groups["Stamp"]


def pcm_curve(folder, key):
    with wave.open(str(folder / (key + ".wav"))) as wav:
        assert (wav.getframerate(), wav.getnchannels(), wav.getsampwidth()) == (48000, 2, 2)
        assert wav.getnframes() % 800 == 0
        audio = array.array("h", wav.readframes(wav.getnframes()))
    rms = [math.sqrt(sum(v*v for v in audio[i:i+1600]) / 1600) for i in range(0, len(audio), 1600)]
    return audio, rms


def check(row, **fields):
    for key, expected in fields.items():
        value = row[key]
        ok = (math.isclose(float(value), expected, abs_tol=0.00002)
              if type(expected) in (float, int) else value == str(expected))
        assert ok, (row["frame"], key, value, expected)


def validate_back_height(rows):
    # The first rendered frame can precede asset activation by one frame.
    start = min(i for i, row in rows.items() if row["a"] == "True")
    assert start in (0, 1)
    rows = {i - start: row for i, row in rows.items()}
    rest = 190*20/1665
    for frame in (0, 29, 33, 48, 89, 90, 93, 108, 126, 149, 150, 179, 182, 197,
                  212, 220, 239, 240, 269, 270, 273, 288, 303, 330, 359, 465, 525, 555):
        check(rows[frame], a=True, aSlotY=rest, aScale=0.8, aRenderedScale=0.8, aQ=3091, aZ=0)
    check(rows[320], a=False)
    for frame in (375, 435, 615):
        check(rows[frame], a=True, aSlotY=0, aScale=1, aRenderedScale=1, aQ=3101)
    check(rows[405], a=True, aSlotY=rest, aScale=1, aQ=3101)
    check(rows[585], aRenderedScale=1.12, aSlotY=rest)
    check(rows[645], aRenderedScale=1.4, aSlotY=0)
    # Move advances on its first frame. Crossing rows only changes the slot offset.
    for n in (3, 18, 36):
        y = rest * (1 - (1 - n/36)**2)
        check(rows[659+n], aSlotY=y, aRenderedY=-2+y, aRenderedScale=1, aQ=3101)
    for frame in (735, 753, 768, 798, 810, 813, 828):
        check(rows[frame], a=True, aSlotY=rest, aRenderedY=float(rows[735]["aRenderedY"]), aRenderedScale=0.8)
    check(rows[885], a=True, aRenderedY=float(rows[555]["aRenderedY"]))


def validate_layers(layers):
    # Default, explicit Z, fade, hideD, explicit reset, then row/all exits.
    for frame, front in ((15, "b"), (45, "a"), (75, "a"), (165, "a"), (195, "a"),
                         (225, "a"), (255, "b"), (285, "a"), (315, "a"), (345, "b")):
        row = layers[frame]
        check(row, a=True, b=True, aZ=0, bZ=0)
        back = "b" if front == "a" else "a"
        assert int(row[front + "Q"]) > int(row[back + "Q"]), (frame, row)


def validate_dialogue_fonts(log):
    bold = "ResourceHanRoundedCN-Bold"
    assert f"[DialogueFonts] name={bold} club={bold} body=ResourceHanRoundedCN-Regular place={bold}" in log


def validate(out):
    folder = out / "observed"
    traces = {key: read_frames(folder, key) for key in CASES}
    with (out / "audio-curves.csv").open("w", newline="", encoding="utf-8") as handle:
        writer = csv.writer(handle)
        writer.writerow(["case", "frame", "logical", "track", "fade", "source", "offline", "rms16"])
        audio = {}
        for key in ("memory", "control", "memory-exit", "portraits", "skip-target", "skip-end"):
            audio[key], levels = pcm_curve(folder, key)
            trace, stamp = traces[key]
            assert len(levels) == sum(i >= 0 for i in trace)
            for i, rms in enumerate(levels):
                row = trace[i]
                writer.writerow([key, i, *(row[k] for k in ("vol", "gain", "fade", "real", "offline")), rms])
            if key == "portraits" or key.startswith("skip-"):
                assert set(stamp) == set(range(67, 98))
                for i, row in stamp.items():
                    check(row, after=69 <= i < 89, audio=i >= 95)
                hit = int(stamp[95]["frame"])
                assert levels[hit] > 0 and not any(levels[hit-15:hit])
                print(key, "stamp 69/89/95, first PCM at", hit, "RMS", round(levels[hit], 2))
            if key.startswith("skip-"):
                check(trace[60], loops=1, old=True, ui=True)
                check(trace[-1], loops=0, old=False, ui=True)
                assert all(trace[i]["old"] == "False" for i in range(61, len(levels)))
                target = key == "skip-target"
                check(trace[65], loops=int(target), fresh=target)
                assert any(levels[70:100]) == target
                assert not any(levels[115:135])

    for key in ("portraits", "spine"):
        rows = traces[key][0]
        for i in range(60):
            t = min(1, i / 42)
            check(rows[i], aTint=0, bTint=0.41 * t*t*(3-2*t))
        check(rows[60], aTint=1)
        end = 462 if key == "portraits" else 60
        for i in range(42):
            t = (i+1) / 42
            check(rows[end+i], bTint=0.41 + (0.004-0.41)*t*t*(3-2*t))
        check(rows[end+43], b=False, bTint=0.004)
    validate_back_height(traces["back-height"][0])
    validate_layers(traces["layers"][0])
    rows = traces["portraits"][0]
    for i in range(60, 90):
        check(rows[i], a=True, aSlot=2, b=False, bSlot=0)
    check(rows[90], a=False, b=True, bSlot=2)
    for i in range(120, 180):
        check(rows[i], a=True, b=False, aSlot=2)
    check(rows[200], aAction=True)
    check(rows[300], a=True, aAction=False, aQ=3101)
    for i in range(312, 432):
        check(rows[i], a=True, aQ=3091, aSlot=32)
    assert float(rows[366]["aX"]) > 5
    for i in (410, 414, 430):
        check(rows[i], aX=-535*20/1665)
    check(rows[432], a=False, b=True, bSlot=32)
    rows = traces["reshow"][0]
    check(rows[16], aAction=True)
    for i in range(27, 147):
        check(rows[i], a=True, aAction=False)
    check(rows[148], a=True, aSlot=32)
    rows = traces["deferred"][0]
    check(rows[20], a=True, aSlot=2)
    check(rows[31], a=False)
    check(rows[72], a=True, aSlot=2, b=True, bSlot=32, bQ=3091)
    for i in (10, 20):
        check(traces["replay"][0][i], aX=-535*20/1665, aSlot=32)
    print("1-7 passed: fades, same-beat order, re-entry, deferred slot, Q and replay ar/al")

    cam = traces["camera"][0]
    check(cam[0], zoom=1, x=0, y=0)
    for i in range(60, 90):
        check(cam[i], zoom=5/3, x=632, y=-111)
    assert max(float(cam[i]["shake"]) for i in range(12, 48)) > 60
    for j in range(38):
        shake = float(cam[12+j]["shake"])
        for start in (12, 90, 150):
            zoom = 1 if start == 12 else 5/3
            check(cam[start+j], shake=shake, spineX=shake/54, outer=1, inner=zoom,
                  spineZoom=zoom, light=start == 150)
    check(cam[213], x=-100, y=-20, zoom=float(cam[212]["zoom"]))
    check(cam[245], x=-200, y=-40, zoom=5/3)
    check(cam[258], zoom=1, x=0, y=0, cam=1.1, extra=1)
    for i in range(288, 318):
        check(cam[i], extra=0, cover=True, cx=300, cs=.5)
    check(cam[318], extra=0, cover=False)
    check(cam[336], extra=0, cover=True, cx=-300, cs=.5)
    check(cam[366], extra=0, cover=False)
    dialogue = traces["dialogue"][0]
    text_log = (folder / "dialogue.log").read_text(encoding="utf-8", errors="replace")
    validate_dialogue_fonts(text_log)
    assert text_log.count("owner=Text") == 2
    first_reset = next(i for i, row in dialogue.items() if float(row["zoom"]) == 1)
    assert first_reset > 18
    for i in range(first_reset):
        check(dialogue[i], zoom=5/3, x=-10, y=-15)
    check(dialogue[first_reset], x=0, y=0)
    anchors = traces["anchors"][0]
    for i, x, y in [(0,632,111), (15,-632,-111), (30,-632,111)]:
        check(anchors[i], x=x, y=y, zoom=5/3)
    check(anchors[45], zoom=1, x=0, y=0)
    for i in range(60, 120):
        check(anchors[i], zoom=5/3, x=-10, y=-15, cam=1.1)
    for i in range(120, 170):
        check(anchors[i], zoom=1, x=0, y=0, cam=1.1)
    print("8-11,17 passed: all anchors, unscaled shake, tween handover, beat reset and covers")

    mem = traces["memory"][0]
    for i in range(252):
        fade = 1-(i-72)/30 if 72 <= i < 87 else 1
        check(mem[i], vol=.5, gain=1, fade=fade, real=.5*fade, offline=.5*fade)
    for i in range(252, 380):
        check(mem[i], vol=0, real=0, offline=0)
    check(mem[139], base="Idle_01", overlay="Start_Idle_01", owned=1)
    check(mem[165], base="Idle_01", overlay="<empty>")
    check(mem[240], base="Idle_01", overlay="", owned=0)
    check(mem[284], fade=1)
    for i in range(88, 192):
        span = slice(i*1600, (i+1)*1600)
        assert audio["control"][span] == audio["memory"][span], ("PCM after cancel", i)
    assert any(audio["memory"][88*1600:192*1600])
    assert not any(audio["memory"][253*1600:380*1600])
    leave = traces["memory-exit"][0]
    check(leave[135], vol=.005, fade=1, real=.005, offline=.005)
    assert 0 < float(leave[151]["fade"]) < 1
    for i in range(153, 210):
        check(leave[i], vol=.005, fade=1, real=.005, offline=.005)
    print("12-16 passed: skip, stamp PCM, interrupted entry/exit, explicit mute and overlay disposal")
    print("observed frames", sum(sum(i >= 0 for i in rows) for rows, _ in traces.values()))
    return traces



def compare_players(out):
    """Compare every video frame (SSIM) and the decoded audio of non-injected scenarios."""
    for key in CLEAN:
        paths = [out / folder / (key + ".mp4") for folder in ("clean", "observed")]
        counts, hashes = [], []
        for path in paths:
            video = json.loads(subprocess.check_output([
                "ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries",
                "stream=nb_frames,avg_frame_rate", "-of", "json", path]))["streams"][0]
            assert video["avg_frame_rate"] == "60/1"
            counts.append(int(video["nb_frames"]))
            samples = subprocess.check_output(["ffmpeg", "-v", "error", "-i", path, "-vn",
                                               "-f", "s16le", "-ar", "48000", "-ac", "2", "-"])
            hashes.append(hashlib.sha256(samples).hexdigest())
        assert counts[0] == counts[1] and hashes[0] == hashes[1], (key, counts, hashes)
        report = key + "-ssim.log"
        subprocess.run(["ffmpeg", "-v", "error", "-i", paths[0], "-i", paths[1],
                        "-filter_complex", "ssim=stats_file=" + report, "-an", "-f", "null", "-"],
                       check=True, cwd=out)
        scores = [float(s) for s in re.findall(r"All:([0-9.]+)", (out / report).read_text())]
        print(key, len(scores), "frames, min SSIM", min(scores), "decoded audio identical")
        assert len(scores) == counts[0] and min(scores) > .98, key


def strips(out, traces):
    from PIL import Image, ImageDraw
    start = int(traces["portraits"][1][69]["frame"]) - 69
    selections = {
        "fade": ("spine", [0, 3, 9, 18, 21, 41, 42, 59, 60, 69, 81, 101]),
        "portraits": ("portraits", [60, 90, 120, 150, 191, 200, 300, 312, 366, 380, 410, 432]),
        "stamp": ("portraits", [start+i for i in (68, 69, 74, 79, 84, 88, 89, 90, 94, 95, 96, 130)]),
        "camera": ("camera", [15, 60, 93, 153, 212, 213, 243, 258, 288, 318, 336, 366]),
        "anchors": ("anchors", [0, 16, 32, 46, 65, 90, 105, 119, 120, 125, 140, 151]),
        "idle": ("memory", [85, 132, 146, 161, 162, 171, 186, 211, 235, 250, 253, 320]),
    }
    for name, (key, frames) in selections.items():
        source = out / "clean" / (key + ".mp4")
        select = "+".join("eq(n\\,%d)" % i for i in frames)
        pixels = subprocess.check_output(["ffmpeg", "-v", "error", "-i", source,
                "-vf", "select=" + select + ",scale=320:180", "-fps_mode", "passthrough",
                "-pix_fmt", "rgb24", "-f", "rawvideo", "-"])
        size = 320*180*3
        assert len(pixels) == len(frames)*size
        sheet = Image.new("RGB", (1280, 600), "#172433")
        draw = ImageDraw.Draw(sheet)
        for j, frame in enumerate(frames):
            at = (320*(j%4), 200*(j//4))
            sheet.paste(Image.frombytes("RGB", (320,180), pixels[j*size:(j+1)*size]), at)
            label = "local %d" % (frame-start) if name == "stamp" else name
            draw.text((at[0]+6, at[1]+182), "%s   frame %d" % (label, frame), fill="white")
        sheet.save(out / (name + "-frames.png"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--verify-only", action="store_true")
    parser.add_argument("--editor", type=Path)
    parser.add_argument("--player", type=Path, help="Unmodified Windows64 player directory")
    parser.add_argument("--fixture", type=Path)
    parser.add_argument("--spine", type=Path, help="Folder with aris_spr atlas, skel and png")
    args = parser.parse_args()
    out = args.out.resolve()
    if not __debug__:
        parser.error("Assertions are required. Do not use python -O.")
    if not args.verify_only:
        if not all((args.editor, args.player, args.fixture, args.spine)):
            parser.error("Provide --editor --player --fixture --spine for a fresh run")
        if out.exists() and any(out.iterdir()):
            parser.error("Use an empty disposable output directory for a fresh run")
        out.mkdir(parents=True, exist_ok=True)
        probe = stage(build(out, args.editor).parent, args.fixture, out/"probe-player", args.spine)
        clean = stage(args.player, args.fixture, out/"clean-player", args.spine)
        for key in CASES:
            render(probe, out, key)
        for key in CLEAN:
            render(clean, out, key, True)
    traces = validate(out)
    strips(out, traces)
    compare_players(out)
    print("All player regressions passed.")


if __name__ == "__main__":
    main()
