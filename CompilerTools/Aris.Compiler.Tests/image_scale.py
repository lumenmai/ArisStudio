"""S16.11 player regression. Requires ffmpeg, Pillow and a private 1280x720 test player.

Supply ScaleBG.png (1920x1080 RGB 22,174,225) and ScaleCover.png (720x480 RGB
248,57,26) in the test player's background and cover libraries. No asset writes.
"""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess

from PIL import Image, ImageChops

from background_replay import export


HEADER = ['load bg testbg ScaleBG.png', 'load cover sample ScaleCover.png',
          'load cover other ScaleCover.png', 'load end', 'bg set testbg']
CASES = {
    'bg': (['wait 0.3', 'bg scale 0 1', 'wait 1.4', 'bg scale 1 1', 'wait 1.4',
            'bg scale 0 0', 'wait 0.4', 'bg reset 0', 'wait 0.4'],
           [5, 15, 24, 34, 44, 65, 84, 98, 113], 'FPPPZPFZF'),
    'cover': (['cover set sample', 'wait 0.3', 'cover scale 0 0.5', 'wait 1',
               'cover hideD', 'cover showD', 'wait 0.4', 'cover scale 1 0.5',
               'wait 1', 'cover clear', 'cover add other 0 0 1 1',
               'cover scale other 0 0', 'wait 1.4', 'cover scale other 1 0', 'wait 0.5'],
              [5, 16, 31, 44, 59, 74, 86, 109, 118, 130], 'FPZZPFZZZF'),
    'coverRace': (['cover set sample', 'wait 0.2', 'cover scale 0 2', 'wait 0.2',
                   'cover hideD', 'cover showD', 'wait 2', 'cover scale 1 0', 'wait 0.3',
                   'cover clear', 'cover add other 0 0 1 2', 'cover scale other 0 0.6',
                   'wait 0.8', 'cover scale other 1 0.6', 'wait 1.5'],
                  [5, 18, 28, 44, 65, 76, 103, 109, 118, 145], 'FZZZZFZZPF'),
}


def check(folder, name, frames, expected, ffmpeg):
    log = (folder / (name + '.log')).read_text(encoding='utf-8', errors='replace')
    status = json.loads((folder / (name + '-status.json')).read_text(encoding='utf-8-sig'))
    if status['phase'] != 'done' or re.search('Exception:|missing script|Failed to load', log, re.I):
        raise RuntimeError(name)
    # Exclude menu and lower UI. Count the blue background or the red cover.
    filters = 'select=' + '+'.join(f'eq(n\\,{n})' for n in frames) + ',crop=1280:555:0:95:exact=1'
    data = subprocess.check_output([ffmpeg, '-v', 'error', '-i', folder / (name + '.mp4'),
                                    '-vf', filters, '-fps_mode', 'vfr', '-pix_fmt', 'rgb24',
                                    '-f', 'rawvideo', '-'])
    size = 1280 * 555 * 3
    if len(data) != len(frames) * size or len(expected) != len(frames):
        raise RuntimeError(f'{name}: missing frames')
    for i, (frame, state) in enumerate(zip(frames, expected)):
        r, g, b = Image.frombytes('RGB', (1280, 555), data[i*size:(i+1)*size]).split()
        mask = ImageChops.subtract(b, r) if name == 'bg' else ImageChops.subtract(r, g)
        count = sum(mask.histogram()[71:])
        full = 700000 if name == 'bg' else 60000
        actual = 'F' if count >= full else 'P' if count else 'Z'
        if state != actual:
            raise AssertionError(f'{name} frame {frame}: expected {state}, got {count} pixels')
    print(name, len(frames), 'frames passed')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--player', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    ffmpeg = shutil.which('ffmpeg')
    if not ffmpeg:
        parser.error('ffmpeg required')
    folder = args.out.resolve()
    folder.mkdir(parents=True, exist_ok=False)
    for name, (lines, frames, expected) in CASES.items():
        export(args.player.resolve(), ffmpeg, folder, name, HEADER + lines, 30, 1)
        check(folder, name, frames, expected, ffmpeg)


if __name__ == '__main__':
    main()
