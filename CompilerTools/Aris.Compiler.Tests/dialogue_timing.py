"""A03 Windows player regression. Run with --player ArisStudio.exe --out NEW_DIR.
Requires ffmpeg and the default Chinese fonts. Check glyphs separately from tc advance.
"""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess


def scenario():
    lines = ['load end', 'text lang zh', 'text mode box', 'text interval 0.04']
    cases = {}

    def sample(text, duration_ms, speaker='测试'):
        lines.append(f'tc `{speaker}` `` `{text}`')
        cases[len(lines)] = (text, duration_ms)
        lines.extend(['wait 0.25', 'text hide', 'wait 0.2'])

    for text in ['甲乙', '甲#n乙', '甲<br>乙', '[ruby=读音]甲[/ruby]#n乙']:
        sample(text, 40)
    sample('甲[wa:80]#n[wa:120]乙', 240)
    sample('甲#n乙[wa:100]', 140)
    sample('[ruby=读音]甲#n乙[/ruby]', 280)
    sample('甲#n#n乙', 520)
    sample('#n甲', 240)
    sample('甲#n', 40)
    lines.append('text interval 0.075')
    sample('甲#n乙', 75)
    lines.append('text interval 0')
    sample('甲[wa:80]#n[wa:120]乙', 200)
    sample('甲#n乙[wa:100]', 100)
    lines.extend(['text interval 0.04', 'text mode frameless'])
    sample('甲#n乙', 280, '')
    sample('甲#n乙', 440)
    lines.append('text mode auto')
    sample('甲#n乙', 40, '')
    return '\n'.join(lines) + '\n', cases


def verify(folder, cases, fps, ffmpeg):
    log = (folder / 'player.log').read_text(encoding='utf-8')
    if re.search(r'Exception|missing script|Unknown command|Export failed', log, re.I):
        raise RuntimeError('Check player.log')
    frames = {int(line): (int(start), int(end)) for line, end, start in re.findall(
        r'^\[ScenarioAdvance\] L(\d+) .*?owner=Text .*?frame=(\d+) enteredFrame=(\d+)', log, re.M)}
    if frames.keys() != cases.keys():
        raise AssertionError(('unexpected dialogue lines', frames.keys(), cases.keys()))
    for line, (text, ms) in cases.items():
        start, end = frames[line]
        # After the reveal/wait budget is exhausted, tc advances on the next tick.
        # At an exact frame boundary a float accumulator can cost one more tick.
        error = (end - start - 1) * 1000 - ms * fps
        if not 0 <= error <= 1000:
            raise AssertionError((line, text, ms, fps, start, end))

    # 1080p Chinese default face. Track the strokes of 甲 and 乙 in separate rows.
    # Checking the first bright frame catches a missing or prematurely revealed glyph.
    probes = [(frames[line], ms) for line, (_, ms) in list(cases.items())[1:6]]
    size = 64 * 120
    pixels = subprocess.check_output([ffmpeg, '-v', 'error', '-i', folder / 'test.mp4', '-an',
        '-frames:v', str(probes[-1][0][1] + 1), '-vf', 'crop=64:120:178:858,format=gray', '-f', 'rawvideo', '-'])
    for (start, end), ms in probes:
        def first(row):
            for frame in range(start, end + 1):
                offset = frame * size + row * (size // 2)
                if sum(v > 193 for v in pixels[offset:offset + size // 2]) > 12:
                    return frame
            raise AssertionError(('missing glyph', start, row))

        gap = first(1) - first(0)
        expected = 40 if ms == 140 else ms  # trailing wait affects completion only
        if not 0 <= gap * 1000 - expected * fps <= 1000:
            raise AssertionError(('glyph gap', start, gap, expected, fps))
    print(f'{fps} fps: {len(frames)} advances and {len(probes)} glyph gaps passed')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--player', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    player, root = args.player.resolve(strict=True), args.out.resolve()
    ffmpeg = shutil.which('ffmpeg')
    if not ffmpeg:
        parser.error('ffmpeg is required')
    root.mkdir(parents=True)
    script = root / 'lines.txt'
    text, cases = scenario()
    script.write_text(text, encoding='utf-8')
    for fps in (30, 60):
        folder = root / str(fps)
        folder.mkdir()
        config, status = folder / 'config.json', folder / 'status.json'
        config.write_text(json.dumps(dict(scriptPath=str(script), outputPath=str(folder / 'test.mp4'),
            statusPath=str(status), ffmpegPath=ffmpeg, width=1920, height=1080, fps=fps, crf=10,
            preset='ultrafast')), encoding='utf-8')
        subprocess.run([player, '-screen-width', '1920', '-screen-height', '1080', '-screen-fullscreen', '0',
                        '--export-config', config, '-logFile', folder / 'player.log'],
                       cwd=player.parent, check=True, timeout=120, creationflags=subprocess.CREATE_NO_WINDOW)
        if json.loads(status.read_text(encoding='utf-8'))['phase'] != 'done':
            raise RuntimeError('Export failed')
        verify(folder, cases, fps, ffmpeg)


if __name__ == '__main__':
    main()
