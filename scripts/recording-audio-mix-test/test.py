"""Synthetic regression: both voices survive; video packets unchanged; 0/1 tracks untouched."""
import hashlib
import json
import math
import pathlib
import struct
import subprocess
import tempfile

root = pathlib.Path(__file__).resolve().parents[2]
def run(*args):
    return subprocess.check_output(args)
def probe(path):
    return json.loads(run('ffprobe', '-v', 'error', '-show_streams', '-show_format', '-of', 'json', str(path)))
def video_hash(path):
    return run('ffmpeg', '-v', 'error', '-i', str(path), '-map', '0:v:0', '-c', 'copy', '-f', 'hash', '-')
with tempfile.TemporaryDirectory(prefix='glean-mix-test-') as tmp:
    tmp = pathlib.Path(tmp)
    runner = tmp / 'runner'
    run('swiftc', '-parse-as-library', '-module-cache-path', str(tmp / 'cache'),
        str(root / 'Sources/SuYanShot/Capture/RecordingAudioMix.swift'),
        str(pathlib.Path(__file__).with_name('Runner.swift')), '-o', str(runner))
    for count in (2, 1, 0):
        movie = tmp / f'{count}.mp4'
        args = ['ffmpeg', '-v', 'error', '-f', 'lavfi', '-i', 'color=size=64x64:rate=10:duration=2']
        for frequency in (440, 880)[:count]:
            args += ['-f', 'lavfi', '-i', f'sine=frequency={frequency}:sample_rate=48000:duration=2']
        args += ['-map', '0:v']
        for index in range(count):
            args += ['-map', f'{index+1}:a']
        args += ['-c:v', 'libx264', '-c:a', 'aac']
        if count:
            args += ['-ac:a:0', '2']
        args += [str(movie)]
        run(*args)
        before = hashlib.sha256(movie.read_bytes()).hexdigest()
        original_video = video_hash(movie)
        run(str(runner), str(movie))
        info = probe(movie)
        assert len([s for s in info['streams'] if s['codec_type'] == 'audio']) == min(1, count)
        assert video_hash(movie) == original_video, 'Video was re-encoded or changed'
        assert abs(float(info['format']['duration']) - 2) < 0.1
        if count < 2:
            assert hashlib.sha256(movie.read_bytes()).hexdigest() == before
        else:
            pcm = run('ffmpeg', '-v', 'error', '-i', str(movie), '-map', '0:a:0', '-ac', '1', '-ar', '48000', '-f', 'f32le', '-')
            samples = struct.unpack('<' + 'f'*(len(pcm)//4), pcm)[4800:86400]
            for hz in (440, 880):
                real = sum(x*math.cos(2*math.pi*hz*i/48000) for i,x in enumerate(samples))
                imag = sum(x*math.sin(2*math.pi*hz*i/48000) for i,x in enumerate(samples))
                amplitude = 2*math.hypot(real, imag)/len(samples)
                assert amplitude > .015, (hz, amplitude)
            assert max(map(abs, samples)) < 1, 'Mixed output clipped'
        print(f'PASS: {count} input audio tracks; duration/video intact')
