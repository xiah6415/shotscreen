"""Run after swift build -c release. Tests native decode of GIF/WebP plus failed-export safety."""
import pathlib
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parents[2]
def run(*args):
    return subprocess.check_output(args)
bin_dir = pathlib.Path(run('swift', 'build', '-c', 'release', '--show-bin-path', '--disable-sandbox').decode().strip())
objects = list((bin_dir / 'libwebp.build').rglob('*.o')) + list((bin_dir / 'CWebPEncoder.build').rglob('*.o'))
assert objects
with tempfile.TemporaryDirectory(prefix='glean-animation-test-') as folder:
    folder = pathlib.Path(folder)
    runner = folder / 'runner'
    run('swiftc', '-parse-as-library', '-module-cache-path', '/private/tmp/glean-audio-module-cache',
        '-I', str(bin_dir / 'CWebPEncoder.build'),
        str(root / 'Sources/SuYanShot/Storage/AnimatedRecordingExporter.swift'),
        str(pathlib.Path(__file__).with_name('Runner.swift')), *map(str, objects), '-o', str(runner))
    movie = folder / 'sample.mp4'
    run('ffmpeg', '-v', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=960x540:rate=24:duration=2',
        '-c:v', 'libx264', str(movie))
    for fmt in ('gif', 'webp'):
        output = folder / ('output.' + fmt)
        output.write_bytes(b'old export')
        print(run(str(runner), str(movie), str(output), fmt).decode())
        data = output.read_bytes()
        if fmt == 'webp':
            assert data[:4] == b'RIFF' and data[8:12] == b'WEBP'
            assert b'ANIM' in data and b'ANMF' in data
        else:
            assert data[:6] in (b'GIF89a', b'GIF87a')
        original = data
        bad = folder / 'bad.mp4'
        bad.write_bytes(b'invalid')
        result = subprocess.run([str(runner), str(bad), str(output), fmt], capture_output=True)
        assert result.returncode != 0
        assert output.read_bytes() == original, 'Failed export overwrote existing file'
    assert not list(folder.glob('.*.webp')) and not list(folder.glob('.*.gif'))
    print('PASS: existing-file replacement and failure cleanup')
