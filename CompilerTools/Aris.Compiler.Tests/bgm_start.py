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


def export(root, ffmpeg, commands, fps=60, start_line=1):
    folder = Path(tempfile.mkdtemp(dir=root))
    script, config = folder / 'test.txt', folder / 'cfg.json'
    status, video, log = folder / 'status.json', folder / 'test.mp4', folder / 'player.log'
    script.write_text(commands + '\nwait 1.4\nend\n', encoding='utf8')
    config.write_text(json.dumps(dict(scriptPath=str(script), statusPath=str(status),
        outputPath=str(video), ffmpegPath=ffmpeg, width=640, height=360, fps=fps, startLine=start_line, crf=22,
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


def check_default(root, ffmpeg):
    # Distinct levels before, inside and past the personal interval make seeks audible in the PCM.
    signal = r'aevalsrc=0.12*sin(2*PI*1000*t)*if(lt(t\,0.2)\,0.1\,if(lt(t\,0.5)\,0.45\,if(lt(t\,0.8)\,1\,0.25))):s=48000:d=3'
    subprocess.run([ffmpeg, '-v', 'error', '-f', 'lavfi', '-i', signal, '-c:a', 'libvorbis',
                    '-q:a', '6', root / 'Extra/Bgm/gate.ogg'], check=True)
    (root / 'Extra/custom_meta.json').write_text(json.dumps({
        'version': 1, 'bgm': {'gate.ogg': {'loopStart': 0.2, 'loopEnd': 0.8}}}), encoding='utf8')
    base = ('load bgm song Extra/Bgm/gate.ogg\nload bgm other Theme_67.ogg\nload l2d room Aris_home\n'
            'load end\nbgm loop song off\nbgm set song\n')
    reset = 'bgm loop song default'
    play, _ = export(root, ffmpeg, base + 'wait 0.35\nbgm once\n' + reset)
    reference = play(0.65)
    assert reference > 0.001
    assert 0.30 < play(0.4) / reference < 0.40
    assert 0.4 < play(0.95) / reference < 0.5 and play(1.25) > 0.95 * reference
    paused, _ = export(root, ffmpeg, base + 'wait 0.35\nbgm pause\nwait 0.2\n' + reset + '\nwait 0.25\nbgm play')
    assert paused(0.7) < 0.02 * reference and paused(1.08) > 0.95 * reference
    past, _ = export(root, ffmpeg, base + 'wait 1.6\n' + reset)
    assert 0.4 < past(1.72) / reference < 0.5 and past(2.05) > 0.95 * reference
    other, _ = export(root, ffmpeg, base + 'wait 0.35\nbgm loop other default')
    assert 0.20 < other(1.25) / reference < 0.30
    stopped, _ = export(root, ffmpeg, base + 'wait 0.55\nbgm stop\n' + reset)
    assert stopped(1.1) < 0.02 * reference
    exiting, _ = export(root, ffmpeg, base.replace('song off', 'song 0 1.8') +
                        'wait 0.55\nl2d show room nointro novoice\nwait 1.25\nl2d hide restorebgm\nwait 0.12\n' +
                        reset + '\nwait 1.2')
    assert 0.4 < exiting(3.05) / reference < 0.5 and exiting(3.36) > 0.95 * reference
    switch = base + 'wait 0.6\nbgm set other\nwait 0.2\n'
    cancelled, report = export(root, ffmpeg, switch + reset + '\nbgm stop\nbgm set song')
    assert 'custom hard cut [0.2, 0.8)' in report
    assert 0.4 < cancelled(1.76) / reference < 0.5
    for commands, expected in [(reset + '\nbgm loop song off', 'full track'),
                               ('bgm loop song off\n' + reset, 'custom hard cut [0.2, 0.8)')]:
        _, report = export(root, ffmpeg, switch + commands + '\nwait 1.1\nbgm set song')
        assert expected in report.rsplit('[BGM]', 1)[-1]
    print('BGM default: play, pause, wrap, isolation, stop, lobby exit and switch order passed.')


def check_full(root, ffmpeg):
    # check_default prepared a three-second file with a personal [0.2, 0.8) range.
    base = ('load bgm song Extra/Bgm/gate.ogg\nload bgm other Theme_67.ogg\nload l2d room Aris_home\n'
            'load end\nbgm set song\nwait 0.55\n')
    full = 'bgm loop song full'
    play, _ = export(root, ffmpeg, base + 'bgm once\n' + full + '\nwait 2.5')
    reference = play(0.65)
    assert reference > 0.001 and 0.20 < play(1.15) / reference < 0.30
    assert 0.4 < play(3.35) / reference < 0.50 and play(3.65) > 0.95 * reference
    manual, _ = export(root, ffmpeg, base.replace('bgm set song', 'bgm loop song 0.2 0.8\nbgm set song') +
                       full + '\nwait 2.5')
    assert 0.20 < manual(1.15) / reference < 0.30 and manual(3.65) > 0.95 * reference
    restored, _ = export(root, ffmpeg, base + full + '\nbgm loop song default')
    assert 0.4 < restored(0.95) / reference < 0.5 and restored(1.25) > 0.95 * reference
    for token in ('Full', 'FULL', '"full"', '`full`', 'fu"ll"', 'full extra'):
        old, _ = export(root, ffmpeg, base + 'bgm once\nbgm loop song ' + token)
        assert old(1.15) < 0.02 * reference, token
    off, _ = export(root, ffmpeg, base + 'bgm once\nbgm loop song off\nwait 2.5')
    assert 0.2 < off(1.15) / reference < 0.30 and off(3.65) < 0.02 * reference
    paused, _ = export(root, ffmpeg, base + 'bgm pause\nwait 0.2\n' + full + '\nwait 0.25\nbgm play')
    assert paused(0.85) < 0.02 * reference and paused(1.10) > 0.95 * reference
    stopped, _ = export(root, ffmpeg, base + 'bgm stop\n' + full)
    assert stopped(1.1) < 0.02 * reference
    other, _ = export(root, ffmpeg, base + 'bgm once\nbgm loop other full')
    assert other(1.15) < 0.02 * reference
    exiting, _ = export(root, ffmpeg, base + 'l2d show room nointro novoice\nwait 1.25\n'
                        'l2d hide restorebgm\nwait 0.12\n' + full + '\nwait 1.4')
    # The first high segment is followed by the low tail, not a second personal cycle.
    assert exiting(2.7) > 0.95 * reference
    for t in (3.05, 3.36, 3.95):
        assert 0.20 < exiting(t) / reference < 0.30
    switch = base + 'bgm set other\nwait 0.2\n'
    cancelled, report = export(root, ffmpeg, switch + full + '\nbgm stop\nbgm set song\nwait 0.8')
    assert 'full track' in report.rsplit('[BGM]', 1)[-1] and 0.20 < cancelled(1.95) / reference < 0.30
    jump = 'load bgm A Extra/Bgm/gate.ogg\nload end\nbgm set A\nbgm once\nbgm loop '
    for token in ('A full', 'A "full"', '"A full"', 'A off', 'A Full', 'A full extra', 'A "" full'):
        seek, _ = export(root, ffmpeg, jump + token + '\nwait 2.8', start_line=6)
        assert seek(0.65) > 0.95 * reference, token
        assert (seek(1.15) > 0.20 * reference) == (token in ('A full', 'A off')), token
        assert (seek(3.65) > 0.95 * reference) == (token == 'A full'), token
    print('BGM full: literal suffix, once, off, pause, stop, other, restore, cancellation and jump passed.')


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
        check_default(sandbox, tool)
        check_full(sandbox, tool)
