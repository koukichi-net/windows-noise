#!/usr/bin/env bash
# フレーズ集(docs/spec/radio-phrases.json)を読み上げて assets/phrases/*.wav を作る(仕様 5.12 節)。
# Ubuntu での準備:
#   apt-get install open-jtalk open-jtalk-mecab-naist-jdic hts-voice-nitech-jp-atr503-m001 python3-scipy
set -euo pipefail
cd "$(dirname "$0")/.."
python3 - <<'PY'
import json, os, subprocess, tempfile
import numpy as np
from scipy.io import wavfile
from scipy.signal import resample_poly

DICTIONARY = '/var/lib/mecab/dic/open-jtalk/naist-jdic'
VOICE = '/usr/share/hts-voice/nitech-jp-atr503-m001/nitech_jp_atr503_m001.htsvoice'
OUTPUT = 'assets/phrases'
RATE = 16000
SHORTEST = 0.65

collection = json.load(open('docs/spec/radio-phrases.json', encoding='utf-8'))
voices = {v['id']: v for v in collection['voices']}
os.makedirs(OUTPUT, exist_ok=True)
for name in os.listdir(OUTPUT):
    if name.endswith('.wav'):
        os.remove(os.path.join(OUTPUT, name))


def stretch(x, factor):
    """声の高さを変えずに、長さを factor 倍にする(WSOLA)。"""
    size, hop, search = 480, 240, 120
    window = np.hanning(size + 1)[:size]
    padded = np.concatenate([np.zeros(search), x, np.zeros(size + hop + search)])
    length = int(x.size * factor)
    out = np.zeros(length + size)
    previous = None
    for start in range(0, length, hop):
        center = search + int(start / factor)
        position = center
        if previous is not None:
            wanted = padded[previous + hop:previous + hop + size]
            scores = [np.dot(wanted, padded[p:p + size]) for p in range(center - search, center + search + 1)]
            position = center - search + int(np.argmax(scores))
        out[start:start + size] += window * padded[position:position + size]
        previous = min(position, padded.size - size - hop)
    return out[:length]


total = 0
with tempfile.TemporaryDirectory() as work:
    raw = os.path.join(work, 'raw.wav')

    def speak(text, voice, speed):
        subprocess.run(
            ['open_jtalk', '-x', DICTIONARY, '-m', VOICE, '-ow', raw, '-s', '48000', '-p', '240',
             '-r', str(speed), '-fm', str(voice['halfTone']), '-a', str(voice['alpha'])],
            input=text.encode(), check=True)
        rate, x = wavfile.read(raw)
        x = resample_poly(x / 32768.0, RATE, rate)
        # 前後の無音を 20 ms だけ残して切る。
        envelope = np.sqrt(np.convolve(x * x, np.ones(160) / 160, 'same'))
        loud = np.nonzero(envelope > envelope.max() * 0.01)[0]
        margin = RATE // 50
        return x[max(0, loud[0] - margin):loud[-1] + margin]

    for phrase in collection['phrases']:
        voice = voices[phrase['voice']]
        x = speak(phrase['reading'], voice, voice['speed'])
        if x.size < SHORTEST * RATE:
            # 「ラジャー」のような短い言葉は話速の指定が効かないので、合成した後に伸ばす。
            x = stretch(x, SHORTEST * RATE / x.size)
        edge = np.linspace(0, 1, RATE // 200)
        x[:edge.size] *= edge
        x[-edge.size:] *= edge[::-1]

        x *= 0.1 / np.sqrt(np.mean(x * x))
        wavfile.write(f"{OUTPUT}/{phrase['id']}.wav", RATE, np.round(np.clip(x, -1, 1) * 32767).astype(np.int16))
        seconds = x.size / RATE
        total += seconds
        print(f"{phrase['id']} {seconds:4.2f} s  peak {np.abs(x).max():.2f}  {phrase['text']}")
print(f'{len(collection["phrases"])} phrases, {total:.0f} s')
PY
