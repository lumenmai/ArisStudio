"""S22.30: compare a one-field banner2 with a single title on a private AS player."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess

from background_replay import export


def check(folder, player, ffmpeg):
    def frames(key, command, lang='zh', seek=False):
        lines = ['load bg room BG_CommitteeRoom.jpg', 'load end', 'bg set room',
                 'text lang ' + lang, 'wait 0.3', command, 'wait 0.8']
        if player:
            export(player, ffmpeg, folder, key, lines, 30, 6 if seek else 1)
        status = json.loads((folder / (key + '-status.json')).read_text(encoding='utf-8-sig'))
        log = (folder / (key + '.log')).read_text(encoding='utf-8', errors='replace')
        if status['phase'] != 'done' or re.search('Exception:|missing script|ReplayStageStateBeforeLine error', log, re.I):
            raise RuntimeError(key)
        # Compare the title and its underline throughout the animation, including the fade.
        raw = subprocess.check_output([ffmpeg, '-v', 'error', '-i', folder / (key + '.mp4'),
            '-an', '-vf', 'crop=800:240:240:240', '-f', 'framemd5', '-'])
        hashes = [line.split(b',')[-1] for line in raw.splitlines() if not line.startswith(b'#')]
        if len(hashes) < 105 or len(set(hashes)) < 10:
            raise AssertionError(f'{key}: expected a complete title animation')
        return hashes

    failures = []
    for name, title, lang, seek in (
        ('zh', '"旧标题"', 'zh', False),
        ('ja', '"[ruby=あした]明日[/ruby]の空"', 'ja', False),
        ('seek', '"放学 以后"', 'zh', True),
    ):
        single = frames(name + '-single', 'banner ' + title, lang, seek)
        legacy = frames(name + '-legacy', 'banner2 ' + title, lang, seek)
        if single != legacy:
            failures.append(name)
        if name == 'zh':
            empty = frames('empty-chapter', 'banner2 "" ' + title)
            chapter = frames('empty-title', 'banner2 ' + title + ' ""')
            double = frames('double', 'banner2 "第一幕" ' + title)
            if empty != single or len({single[54], chapter[54], double[54]}) != 3:
                failures.append('two-field controls')
        print(name, len(single), len(legacy), 'frames, identical:', single == legacy, flush=True)
    if failures:
        raise AssertionError(f'Unexpected title rendering: {failures}')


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
