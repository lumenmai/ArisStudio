"""S15.15 / S16.4: compare exports from frame zero and from a source line on a private AS player.

Requires BG_CommitteeRoom_Night, BG_CommitteeRoom and ffmpeg. Use --out with a new
directory, or --check with a previous run to recheck its logs and video frames.
"""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess


def export(player, ffmpeg, folder, key, lines, fps, start):
    script, config = folder / (key + '.txt'), folder / (key + '.json')
    script.write_text('\n'.join(lines) + '\n', encoding='utf-8')
    config.write_text(json.dumps(dict(scriptPath=str(script), ffmpegPath=ffmpeg,
        outputPath=str(folder / (key + '.mp4')), statusPath=str(folder / (key + '-status.json')),
        width=1280, height=720, fps=fps, startLine=start, crf=15, preset='veryfast', tailSeconds=0.4)),
        encoding='utf-8')
    subprocess.run([player, '-screen-width', '1280', '-screen-height', '720', '-screen-fullscreen', '0',
                    '--export-config', config, '-logFile', folder / (key + '.log')],
                   cwd=player.parent, check=True, timeout=90, creationflags=subprocess.CREATE_NO_WINDOW)


def sample(folder, key, fps, ffmpeg):
    log = (folder / (key + '.log')).read_text(encoding='utf-8', errors='replace')
    status = json.loads((folder / (key + '-status.json')).read_text(encoding='utf-8-sig'))
    if status['phase'] != 'done' or re.search('Exception:|missing script|ReplayStageStateBeforeLine error', log, re.I):
        raise RuntimeError(key)
    # Anchor to the actual showD frame. Check the entire preceding 0.4 s hold,
    # excluding the top bar and text area. Never infer the handover from wait seconds.
    holds = re.findall(r'\[ScenarioAdvance\] L\d+ .*?owner=Wait .*?frame=(\d+) enteredFrame=(\d+)', log)
    if len(holds) < 2:
        raise RuntimeError(f'{key}: missing hold')
    end, start = map(int, holds[-2])
    if end - start != round(0.4 * fps):
        raise AssertionError(f'{key}: unexpected hold length')
    video = folder / (key + '.mp4')
    raw = subprocess.check_output([ffmpeg, '-v', 'error', '-i', video, '-vf',
        'crop=960:360:160:120,scale=240:90', '-pix_fmt', 'gray', '-f', 'rawvideo', '-'])
    size = 240 * 90
    values = [sum(raw[i:i + size]) / size for i in range(0, len(raw), size)]
    if start < 0 or end >= len(values) or min(values[end + 1:]) < 180:
        raise AssertionError(f'{key}: new background did not become visible after showD')
    return values[start:end]


def check(folder, player, ffmpeg):
    initial = 'bg set BG_CommitteeRoom_Night'
    change = 'bg change BG_CommitteeRoom'
    tail = ['wait 0.4', 'bg showD', 'wait 0.4']
    failures = []
    checks = 0
    for fps in (30, 60):
        def run(name, prefix, start):
            key = f'{fps}-{name}'
            if player:
                export(player, ffmpeg, folder, key, prefix + tail, fps, start)
            return sample(folder, key, fps, ffmpeg)

        reference = {}
        for op in ('show', 'hide'):
            for delay in ('0', '0.1', '0.25', '0.4', '0.5'):
                name = f'{op}-{delay}'
                prefix = [initial, 'bg ' + op, 'wait ' + delay, change]
                normal = run(name + '-full', prefix, 1)
                seek = run(name + '-jump', prefix, 5)
                error = max(abs(a - b) for a, b in zip(normal, seek))
                if error > 1 or max(seek) - min(seek) > 1:
                    failures.append((fps, name, error))
                reference[op, delay] = normal[0]

        half = reference['hide', '0.25']
        lit = reference['hide', '0']
        if lit < 180 or reference['hide', '0.5'] > 2 or not 80 < half < 120:
            raise AssertionError(f'{fps}: invalid normal playback reference')
        mid = [initial, 'bg hide', 'wait 0.25']
        # Two 0.125 s waits take 8 or 16 frames. The 0.25 s wait alone takes 8 or 15.
        cases = [
            ('dark-seek', [initial, 'bg hideD', change], 4, 0),
            ('beatstart-edge', mid + ['beat:', '  bg scale 1 0', '  ' + change, 'end beat'], 6, half),
            ('marker-edge', mid + ['target test', change], 4, half),
            ('targetChange-edge', mid + [change], 4, half),
            ('reveal-seek', [initial, 'bg reveal BG_CommitteeRoom_Night', 'wait 0.25', change],
             5, reference['show', '0.25']),
            ('interactive-seek', [initial, 'bg hide', '"放学之后。"', change], 5, 0),
            ('camera-seek', mid + ['cam reset 0', change], 6, half),
            ('noWait-seek', [initial, 'bg hide', change], 4, lit),
            ('split-seek', [initial, 'bg hide', 'wait 0.125', 'wait 0.125', change], 6, lit * 7 / 15),
            ('startWait-edge', mid + ['wait 0.1', change], 4, half - lit * 0.2),
            ('double-seek', mid + ['bg change BG_CommitteeRoom_Night', 'wait 0.1', change], 7, half),
        ]
        # S16.4: alpha is sampled at change, including when hide takes over a
        # partially transparent image. Compare the held frames to a known fade.
        for label, prefix, expected in (
            ('alpha', [initial, 'bg alpha 0 0.5', 'wait 0.25', change], half),
            ('alpha-hide', [initial, 'bg alpha 0.5 0', 'bg hide', 'wait 0.25', change], half / 2),
            ('alpha-zero', [initial, 'bg alpha 0 0', change], 0),
        ):
            for mode, start in (('full', 1), ('seek', len(prefix) + 1)):
                cases.append((label + '-' + mode, prefix, start, expected))
        for verb in ('set', 'fade', 'crossfade', 'reveal'):
            key = ('revealEnd' if verb == 'reveal' else verb) + '-seek'
            cases.append((key, [initial, 'bg hideD', f'bg {verb} BG_CommitteeRoom'], 4, lit))
        for key, prefix, start, expected in cases:
            checks += 1
            if any(abs(v - expected) > 2 for v in run(key, prefix, start)):
                failures.append((fps, key))
    if failures:
        raise AssertionError(failures)
    print(f'Static BG replay passed at 30 and 60 fps: 20 pairs, {checks} additional checks.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--player', type=Path)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument('--out', type=Path)
    mode.add_argument('--check', type=Path)
    args = parser.parse_args()
    tool = shutil.which('ffmpeg')
    if not tool or bool(args.out) != bool(args.player):
        parser.error('Require ffmpeg and either --check DIR or --player EXE --out DIR')
    root = (args.out or args.check).resolve()
    if args.out:
        root.mkdir(parents=True)
    check(root, args.player.resolve(strict=True) if args.player else None, tool)
