"""A05 Windows player regression. Run with --player PATH/ArisStudio.exe and ffmpeg on PATH.

Use a private player copy with synthetic tones. Never read or replace the user's music.
"""
import argparse
import array
import json
import math
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


def prepare(source, root, ffmpeg):
    for item in ('ArisStudio.exe', 'UnityPlayer.dll', 'UnityCrashHandler64.exe'):
        shutil.copy2(source / item, root)
    for folder in ('ArisStudio_Data', 'MonoBleedingEdge', 'Data/Tables', 'Data/Fonts', 'Data/Effect'):
        shutil.copytree(source / folder, root / folder)
    for folder in ('0Txt', 'Data/L2D', 'Data/Bgm', 'Extra/Bgm'):
        (root / folder).mkdir(parents=True)
    for pattern in ('l2d_bgm_map.json', 'Aris_home*', 'CH0070_home*'):
        for path in (source / 'Data/L2D').glob(pattern):
            shutil.copy2(path, root / 'Data/L2D')
    for name, duration in [('Theme_67', 5), ('Theme_264', 135)]:
        subprocess.run([ffmpeg, '-v', 'error', '-f', 'lavfi', '-i',
                        f'sine=frequency=1000:sample_rate=48000:duration={duration}',
                        '-c:a', 'libvorbis', '-q:a', '6', root / f'Data/Bgm/{name}.ogg'], check=True)
    shutil.copy2(root / 'Data/Bgm/Theme_67.ogg', root / 'Extra/Bgm/cal.ogg')


def export(root, ffmpeg, commands, fps=60):
    folder = Path(tempfile.mkdtemp(dir=root))
    script, config = folder / 'test.txt', folder / 'cfg.json'
    status, video, log = folder / 'status.json', folder / 'test.mp4', folder / 'player.log'
    script.write_text(commands + '\nwait 1.4\nend\n', encoding='utf8')
    config.write_text(json.dumps(dict(scriptPath=str(script), statusPath=str(status),
        outputPath=str(video), ffmpegPath=ffmpeg, width=640, height=360, fps=fps, crf=22,
        preset='ultrafast', tailSeconds=0.3)), encoding='utf8')
    subprocess.run([root / 'ArisStudio.exe', '-screen-width', '640', '-screen-height', '360',
                    '-screen-fullscreen', '0', '--export-config', config, '-logFile', log],
                   cwd=root, timeout=90, check=True)
    report = log.read_text(encoding='utf8')
    if (json.loads(status.read_text(encoding='utf8'))['phase'] != 'done' or
            re.search('Exception|missing script|Unknown command|Export failed', report, re.I)):
        raise RuntimeError(report[-2000:])
    pcm = array.array('f', subprocess.check_output([ffmpeg, '-v', 'error', '-i', video,
        '-vn', '-ac', '1', '-ar', '48000', '-f', 'f32le', '-']))

    def rms(t):
        # The first video tick precedes the source. Use a 10 ms window at 48 kHz.
        start = round((t + 1 / fps) * 48000)
        return math.sqrt(sum(x * x for x in pcm[start:start + 480]) / 480)
    return rms, report


def check(root, ffmpeg):
    room = 'load l2d room Aris_home\n'
    show = 'l2d show room nointro novoice'
    base = room + 'load bgm song Theme_67.ogg\nload end\n'
    full, _ = export(root, ffmpeg, room + 'load end\n' + show)
    reference = full(0.7)
    assert reference > 0.001, 'missing calibration tone'

    def envelope(rms, fade, delay=0):
        for t in (0, 0.05, 0.15, 0.25, 0.30, 0.50):
            value = rms(t) / reference
            expected = max(0, min(1, (t + 0.005 - delay) / 0.5)) if fade else 1
            assert abs(value - expected) < 0.02, (t, value, expected)

    envelope(full, True)
    envelope(export(root, ffmpeg, room + 'load end\n' + show, 30)[0], True)
    envelope(export(root, ffmpeg, room + 'load end\nl2d bind room Extra/Bgm/cal.ogg\n' + show)[0], True)
    short = 'bgm loop song 0 0.05\n'
    # Ordinary scenario playback keeps its existing one-tick delay.
    envelope(export(root, ffmpeg, base + short + 'bgm set song')[0], True, delay=1 / 60)
    bounded, report = export(root, ffmpeg, base.replace('Theme_67', 'Theme_264') + short + show + ' bgm=song')
    assert '0.75 -> 131.25s' in report
    envelope(bounded, False)
    manual, report = export(root, ffmpeg, base + 'bgm loop song 0 1\n' + short + show + ' bgm=song')
    assert '0 -> 1s' in report
    envelope(manual, False)
    for bad in (short, 'bgm loop 0 0.05\n'):
        interrupted, _ = export(root, ffmpeg, base + 'bgm set song\nwait 0.15\n' +
                                show + ' bgm=song\nwait 0.15\n' + bad)
        assert 0.1 < interrupted(0.2) / reference < 0.4
        assert interrupted(0.63) < 0.1 * reference
        assert interrupted(1.25) > 0.95 * reference
    for command in ('bgm down', 'bgm stop fade 1', 'bgm fade 0 1'):
        outgoing, _ = export(root, ffmpeg, base + 'bgm set song\nwait 0.8\n' +
                             show + ' bgm=song\nwait 0.25\n' + command)
        assert 0.25 < outgoing(1.15) / reference < 0.55, command
        assert outgoing(1.35) < outgoing(1.15), command
    print('A05 Memory, Extra, script intervals and gain handoff passed.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--player', type=Path, required=True)
    args = parser.parse_args()
    tool = shutil.which('ffmpeg')
    if not tool or not args.player.is_file():
        parser.error('ffmpeg and ArisStudio.exe are required')
    with tempfile.TemporaryDirectory(prefix='as-bgm-start-') as directory:
        sandbox = Path(directory)
        prepare(args.player.resolve().parent, sandbox, tool)
        check(sandbox, tool)
