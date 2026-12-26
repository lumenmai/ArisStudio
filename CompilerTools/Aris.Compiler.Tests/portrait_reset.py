"""Check cross-row re-entry and subtitle replay with ffmpeg, Pillow, aris_spr and CharacterActions.json.

Run with --player <ArisStudio.exe> --out <new scratch directory>.
Compare rendered poses against same-run references, including the old failure
(position restored, scale still from the other row). No project edits or probes.
"""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess

from PIL import Image, ImageChops, ImageStat


def scenario():
    lines = ['load spr a aris_spr', 'load end', 'spr autolayout off', 's a z 2.5']
    samples = {}

    def sample(label, expected, *actions, bound=None):
        lines.extend(actions)
        lines.append('wait 1')
        samples[len(lines)] = label, expected, bound

    for source, target in [('f3', 'b2'), ('b2', 'f3')]:
        start = 's a showD ' + source
        sample('reference', source, start)
        # A move keeps its starting scale, even when its endpoint is in the other row.
        sample('reference', source + '-wrong-scale', 's a showD ' + target, 's a move ' + source + ' 0s')
        for verb in ('pos', 'x'):
            prefix = [start, 's a ' + verb + ' ' + target, 'wait 0.2']
            for exit_ in ('hideD', 'dl', 'dr', 'falldownLAuto', 'falldownRAuto'):
                sample(f'{source} {verb} {exit_}', target, *prefix, 's a ' + exit_, 'wait 2', 's a showD', bound=source)
            fade = [*prefix, 's a hide', 'wait 1']
            for entry in ('show', 'showD', 'ar', 'al'):
                expected = target if entry in ('show', 'showD') else source
                sample(f'{source} {verb} hide {entry}', expected, *fade, 's a ' + entry, bound=source)
            sample(f'{source} {verb} named keep', target, *fade, 's a hideD', 's a showD', bound=source)
            sample(f'{source} {verb} skip hidden', target, *fade, 's all hideD', 's a showD', bound=source)
            sample(f'{source} {verb} explicit entry', target, *prefix, 's a hideD', 's a ar ' + target, bound=target)
    return '\n'.join(lines) + '\n', samples


def compare(folder, samples, ffmpeg):
    log = (folder / 'player.log').read_text(encoding='utf-8', errors='replace')
    if re.search(r'Exception|missing script|Unknown command|Export failed|CharacterActions\.json: missing', log, re.I):
        raise RuntimeError('Check player.log')
    # The render queue follows the bound controller even when the visible row differs.
    writes = {int(line): (float(z), int(queue), int(controller)) for z, queue, line, controller in re.findall(
        r'^\[PortraitLayer\] id=a z=([\d.-]+) Q=(\d+) .*\n'
        r'\[PortraitWrite\] line=(\d+) id=a .*?controller=(\d+) ', log, re.M)}
    for line, (label, _, bound) in samples.items():
        if bound:
            expected = (2.5, 3101, 4) if bound == 'f3' else (2.5, 3091, 64)
            if writes.get(line - 1) != expected:
                raise AssertionError((label, 'Z, Q, controller', writes.get(line - 1), expected))
    frames = {int(line): int(frame) - 3 for line, frame in re.findall(
        r'^\[ScenarioAdvance\] L(\d+) .*?cause=Wait .*?frame=(\d+) ', log, re.M)}
    selection = '+'.join(f'eq(n\\,{frames[line]})' for line in samples)
    raw = subprocess.check_output([ffmpeg, '-v', 'error', '-i', folder / 'poses.mp4',
                                   '-vf', 'select=' + selection + ',scale=320:180,format=gray',
                                   '-fps_mode', 'passthrough', '-f', 'rawvideo', '-'])
    size = 320 * 180
    if len(raw) != size * len(samples):
        raise RuntimeError('Missing rendered frames')
    poses = [(label, expected, Image.frombytes('L', (320, 180), raw[i*size:(i+1)*size]))
             for i, (label, expected, _) in enumerate(samples.values())]
    refs = {expected: image for label, expected, image in poses if label == 'reference'}

    def distance(a, b):
        return ImageStat.Stat(ImageChops.difference(a, b)).mean[0]

    # Reject missing portraits or indistinguishable controls before classifying.
    gap = min(distance(a, b) for k, a in refs.items() for j, b in refs.items() if k != j)
    if gap < 2:
        raise AssertionError(f'Indistinct references ({gap:.2f})')
    failures = []
    for label, expected, image in poses:
        if label == 'reference':
            continue
        error = distance(image, refs[expected])
        if error >= gap / 2:
            nearest = min(refs, key=lambda k: distance(image, refs[k]))
            failures.append(f'{label}: expected {expected}, nearest {nearest}, error {error:.2f}')
    print(f'{len(poses)-len(refs)} reentries, {len(failures)} failures, reference gap {gap:.2f}')
    if failures:
        raise AssertionError('\n'.join(failures))


def check_subtitle_replay(player, ffmpeg, folder):
    """A historical title clears text. A mixed beat waits for its longest blocking slot."""
    from background_replay import export

    head = ['load spr a aris_spr', 'load end']
    pair = ['  stm smooth next=done "甲"', '  st instant next=now "乙"']
    visible = {}
    for key, commands in (
            ('chapter', ['st instant next=now "旧字幕不能残留"', 'banner "新章"']),
            ('mixed', ['s a showD f3', 's a scale 0 2', 'beat:', *pair, 'end beat']),
            ('reverse', ['s a showD f3', 's a scale 0 2', 'beat:', *reversed(pair), 'end beat'])):
        script = head + commands + ['wait 0.6']
        export(player, ffmpeg, folder, key, script, 30, len(script))
        status = json.loads((folder / (key + '-status.json')).read_text(encoding='utf-8-sig'))
        if status['phase'] != 'done':
            raise RuntimeError(key)
        # Exclude the top bar. Two subtitle glyphs are much smaller than the portrait.
        pixels = subprocess.check_output([ffmpeg, '-v', 'error', '-i', folder / (key + '.mp4'),
            '-ss', '0.15', '-vframes', '1', '-vf', 'crop=1280:634:0:86', '-pix_fmt', 'gray', '-f', 'rawvideo', '-'])
        if len(pixels) != 1280 * 634:
            raise AssertionError(f'{key}: missing frame')
        visible[key] = sum(value > 24 for value in pixels)
    if visible['chapter'] or not all(0 < visible[key] < 5000 for key in ('mixed', 'reverse')):
        raise AssertionError(visible)
    print('Subtitle replay pixels:', visible)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--player', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    player, folder = args.player.resolve(strict=True), args.out.resolve()
    ffmpeg = shutil.which('ffmpeg')
    if not ffmpeg:
        parser.error('ffmpeg is required')
    if not (player.parent / 'Data/Effect/CharacterActions.json').is_file():
        parser.error('Provide Data/Effect/CharacterActions.json for the fall animations')
    folder.mkdir(parents=True)
    text, samples = scenario()
    script = folder / 'poses.txt'
    script.write_text(text, encoding='utf-8')
    config = folder / 'export.json'
    status = folder / 'status.json'
    config.write_text(json.dumps(dict(scriptPath=str(script), outputPath=str(folder / 'poses.mp4'),
        statusPath=str(status), ffmpegPath=ffmpeg, width=640, height=360, fps=30, crf=12,
        preset='ultrafast')), encoding='utf-8')
    subprocess.run([player, '-screen-width', '640', '-screen-height', '360', '-screen-fullscreen', '0',
                    '--trace-portrait-queues', '--export-config', config, '-logFile', folder / 'player.log'],
                   cwd=player.parent, check=True, timeout=120, creationflags=subprocess.CREATE_NO_WINDOW)
    if json.loads(status.read_text(encoding='utf-8'))['phase'] != 'done':
        raise RuntimeError('Export failed')
    compare(folder, samples, ffmpeg)
    check_subtitle_replay(player, ffmpeg, folder)


if __name__ == '__main__':
    main()
