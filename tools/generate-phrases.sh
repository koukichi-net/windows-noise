#!/usr/bin/env bash
# フレーズ集(docs/spec/radio-phrases.json)を Style-Bert-VITS2 で読み上げて assets/phrases/*.wav を作る(仕様 5.12 節)。
#
#   tools/generate-phrases.sh            全部作り直す
#   tools/generate-phrases.sh g01 v03    指定したフレーズだけ作り直す
#
# Python 3.11 の環境に、次のパッケージを入れておく。PYTHON でその環境の python を指定できる。
#   pip install style-bert-vits2==2.5.0 'torch<2.5' 'transformers<4.50' 'numpy<2' 'setuptools<80' scipy
# 初回は、音声モデル(約 1 GB)と日本語 BERT(約 1.3 GB)を Hugging Face から取得する。メモリは 4 GB ほど使う。
#
# 読みが崩れたフレーズは、JSON の seed(既定 1)と length(既定 1.0。大きいほどゆっくり)を変えて作り直す。
set -euo pipefail
cd "$(dirname "$0")/.."
"${PYTHON:-python3}" - "$@" <<'PY'
import json, os, sys
from pathlib import Path
# 文の長さごとに計算の準備を貯め込んでメモリを使い切るので、貯める数を絞る。
os.environ.setdefault('LRU_CACHE_CAPACITY', '1')
os.environ.setdefault('ONEDNN_PRIMITIVE_CACHE_CAPACITY', '1')
import numpy as np
import torch
from huggingface_hub import hf_hub_download, list_repo_files
from scipy.io import wavfile
from scipy.signal import resample_poly
from style_bert_vits2.constants import Languages
from style_bert_vits2.nlp import bert_models
from style_bert_vits2.tts_model import TTSModel

MODELS = 'litagin/style_bert_vits2_jvnv'
REVISION = '205830ca1d49e666ddfbf2a755f0108e9cade4dd'
BERT = 'ku-nlp/deberta-v2-large-japanese-char-wwm'
OUTPUT = Path('assets/phrases')
RATE = 16000

torch.set_num_threads(1)  # スレッド数で結果が変わらないようにする
collection = json.loads(Path('docs/spec/radio-phrases.json').read_text(encoding='utf-8'))
phrases = [p for p in collection['phrases'] if not sys.argv[1:] or p['id'] in sys.argv[1:]]
ids = {p['id'] for p in collection['phrases']}
for path in OUTPUT.glob('*.wav'):
    if path.stem not in ids:
        path.unlink()

bert_models.load_model(Languages.JP, BERT)
bert_models.load_tokenizer(Languages.JP, BERT)

for voice in collection['voices']:
    mine = [p for p in phrases if p['voice'] == voice['id']]
    if not mine:
        continue
    files = {}
    for name in ('config.json', 'style_vectors.npy', '.safetensors'):
        repo_file = next(f for f in list_repo_files(MODELS, revision=REVISION)
                         if f.startswith(voice['model'] + '/') and f.endswith(name))
        files[name] = Path(hf_hub_download(MODELS, repo_file, revision=REVISION))
    model = TTSModel(model_path=files['.safetensors'], config_path=files['config.json'],
                     style_vec_path=files['style_vectors.npy'], device='cpu')
    for phrase in mine:
        seed = phrase.get('seed', 1)
        torch.manual_seed(seed)
        np.random.seed(seed)
        rate, x = model.infer(phrase['reading'], language=Languages.JP, style='Neutral', line_split=False,
                              sdp_ratio=0.2, noise=0.5, noise_w=0.6, length=phrase.get('length', 1.0))
        divisor = np.gcd(rate, RATE)
        x = resample_poly(x / 32768.0, RATE // divisor, rate // divisor)

        # 前後の無音を 20 ms だけ残して切る。
        envelope = np.sqrt(np.convolve(x * x, np.ones(160) / 160, 'same'))
        loud = np.nonzero(envelope > envelope.max() * 0.01)[0]
        margin = RATE // 50
        x = x[max(0, loud[0] - margin):loud[-1] + margin]
        edge = np.linspace(0, 1, RATE // 200)
        x[:edge.size] *= edge
        x[-edge.size:] *= edge[::-1]

        x *= 0.1 / np.sqrt(np.mean(x * x))
        wavfile.write(OUTPUT / f"{phrase['id']}.wav", RATE, np.round(np.clip(x, -1, 1) * 32767).astype(np.int16))
        print(f"{phrase['id']} {x.size / RATE:4.2f} s  peak {np.abs(x).max():.2f}  {phrase['text']}", flush=True)
PY
