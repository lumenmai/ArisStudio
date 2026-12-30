"""S15.7. Export with a private Windows player and check the decoded companion track."""
import argparse
import array
import json
import math
from pathlib import Path
import re
import shutil
import subprocess


def check(player, ffmpeg, folder):
    folder.mkdir(parents=True, exist_ok=False)
    lines = ['load end', 'wait 0.5']
    expected = [False]
    for off, clear, on in [('off', 'fx clear', 'on'), ('0', 'fx reset', '1'),
                           ('mute', 'bgfx hide', 'unmute'), ('false', 'fx hide rain', 'true')]:
        lines.extend(['fx show BG_Rain_L', 'wait 1', f'fx audio {off}', clear,
                      'bgfx show rain', 'wait 1', f'fx audio {on}', 'wait 1',
                      'fx show rain', 'wait 1', 'fx clear', 'wait 1'])
        expected.extend([True, False, False, True, False])
    lines.extend(['rain show', 'fx audio off', 'fx reset', 'fx show snow',
                  'wait 1', 'rain hide', 'wait 1'])
    expected.extend([True, False])
    script, config = folder / 'fx.txt', folder / 'config.json'
    video, status, log = folder / 'fx.mp4', folder / 'status.json', folder / 'player.log'
    script.write_text('\n'.join(lines) + '\n', encoding='utf8')
    config.write_text(json.dumps(dict(scriptPath=str(script), ffmpegPath=ffmpeg,
        outputPath=str(video), statusPath=str(status), width=640, height=360,
        fps=30, preset='ultrafast', tailSeconds=0.4)), encoding='utf8')
    subprocess.run([player, '-screen-width', '640', '-screen-height', '360', '-screen-fullscreen', '0',
                    '--export-config', config, '-logFile', log], cwd=player.parent,
                   timeout=120, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
    report = log.read_text(encoding='utf8', errors='replace')
    if (json.loads(status.read_text(encoding='utf-8-sig'))['phase'] != 'done' or
            re.search(r'Exception:|Unknown command|Export failed', report, re.I)):
        raise RuntimeError(report[-1800:])
    pcm = array.array('f', subprocess.check_output([ffmpeg, '-v', 'error', '-i', video,
        '-vn', '-ac', '2', '-ar', '48000', '-f', 'f32le', '-']))
    waits = re.findall(r'\[ScenarioAdvance\] L(\d+) .*?owner=Wait .*?frame=(\d+) enteredFrame=(\d+)', report)
    assert len(waits) == len(expected), waits
    failures = []
    for (line, end, start), audible in zip(waits, expected):
        # Ignore encoder spill around cuts. Require a full 200 ms on both channels.
        midpoint = (int(start) + int(end)) * 1600
        window = pcm[midpoint - 9600:midpoint + 9600]
        assert len(window) == 19200, line
        rms = math.sqrt(sum(x*x for x in window) / len(window))
        if (audible and rms < 0.001) or (not audible and rms > 0.00002):
            failures.append((line, 'sound' if audible else 'silence', round(rms, 6)))
    if failures:
        raise AssertionError(failures)
    print(f'FX audio: {len(waits)} intervals passed')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--player', type=Path, required=True)
    parser.add_argument('--ffmpeg', default=shutil.which('ffmpeg'))
    parser.add_argument('--out', type=Path, required=True, help='New, isolated output directory')
    args = parser.parse_args()
    check(args.player.resolve(), args.ffmpeg, args.out.resolve())
