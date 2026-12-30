"""S22.28. Run against a private AS player with BG_CommitteeRoom.jpg and ffmpeg."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess

from background_replay import export


def contrast(folder, key, ffmpeg):
    status = json.loads((folder / (key + '-status.json')).read_text(encoding='utf-8-sig'))
    log = (folder / (key + '.log')).read_text(encoding='utf-8', errors='replace')
    if status['phase'] != 'done' or re.search('Exception:|missing script|ReplayStageStateBeforeLine error', log, re.I):
        raise RuntimeError(key)
    # Sample the final hold. The left half of the classroom contains high-contrast edges.
    pixels = subprocess.check_output([ffmpeg, '-v', 'error', '-sseof', '-0.3',
        '-i', folder / (key + '.mp4'), '-vf', 'crop=608:480:16:120,format=gray',
        '-frames:v', '1', '-f', 'rawvideo', '-'])
    if len(pixels) != 608 * 480:
        raise RuntimeError(f'{key}: missing frame')
    # Horizontal luma differences decrease as the blur radius grows. Skip row seams.
    return sum(abs(a - b) for i, (a, b) in enumerate(zip(pixels, pixels[1:]), 1)
               if i % 608) / (607 * 480)


def check(folder, player, ffmpeg):
    def run(key, command, start=1):
        lines = ['load bg room BG_CommitteeRoom.jpg', 'load end', 'bg set room',
                 'ui hideD all', 'wait 0.5', 'filter ' + command, 'wait 0.5']
        if player:
            export(player, ffmpeg, folder, key, lines, 30, start)
        return contrast(folder, key, ffmpeg)

    levels = [run(f'bg-{n}', f'bg blur {n} 0') for n in (0, 0.5, 1, 2, 3)]
    print('Background edge contrast:', levels)
    if not all(a > b for a, b in zip(levels, levels[1:])):
        raise AssertionError('background blur must keep increasing through 3')
    for key, command, start, expected in (
        ('above', 'bg blur 4 0', 1, levels[-1]),
        ('below', 'bg blur -1 0', 1, levels[0]),
        ('default', 'bg blur', 1, levels[2]),
        ('alias', 'back blur 2 0', 1, levels[3]),
        ('seek', 'bg blur 3 1', 7, levels[-1]),
        ('screen', 'blur 3 0', 1, run('screen-one', 'blur 1 0')),
    ):
        actual = run(key, command, start)
        if abs(actual - expected) > 0.02:
            raise AssertionError((key, expected, actual))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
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
