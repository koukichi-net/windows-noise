# Windows Noise

マイクの声に、無線通信らしいノイズと音質の変化をリアルタイムに加え、ボイスチャットアプリへ渡す Windows アプリです。ゲームの裏で動かせるように、負荷を小さく作っています。

録音したノイズを重ねるのではなく、変調、電波の伝わり方、受信機の復調とスケルチを計算しています。そのため、信号が弱くなると声が途切れ、送信が終わるとスケルチの「ザッ」という音が入ります。

## 必要なもの

- Windows 11、または Windows 10(バージョン 2004 以降)
- [VB-CABLE](https://www.vb-cable.com)(仮想オーディオケーブル。VB-Audio Software のドネーションウェアで、このアプリには含まれていません)

## 使い方

1. 公式サイトから VB-CABLE を入れ、Windows を再起動します。
2. `WindowsNoise-Setup.exe` でアプリを入れ、スタートメニューの「Windows Noise」を起動します。管理者権限は要りません。仮想マイクの出力先には「CABLE Input」が自動で選ばれます。
3. ボイスチャットアプリの入力デバイスを「CABLE Output」にし、ノイズ抑制、エコー除去、自動音量調整を切ります。
4. 「開始」を押し、プリセットを選んで話します。

「他局が割り込む」を押すと、「感度ありますか、どうぞ」のような無線の定型フレーズを 1 つ流します。混信や偶発イベントの声も同じです。フレーズの分類はプリセットに合わせて変わり、「詳細調整」で選ぶこともできます。

「テスト送信」と「モニター」を使うと、相手にどう聞こえるかを自分のヘッドホンで確かめられます。

### ゲームで使うとき

- 最小化すると通知領域に入り、画面の更新を止めます。
- ゲーム側がプッシュトゥトークの場合、ゲームのキーを離すとすぐに送信が止まるので、終了音やスケルチテールは相手に届きません。話し終えてから 1 秒ほどキーを押したままにしてください。
- キー入力は読み取るだけで、キーやマウスの操作を作り出したり、ゲームのプロセスに触れたりすることはありません。ただし、アンチチートとの相性は保証できません。VB-CABLE を入れたら、先にゲームを起動して警告が出ないことを確かめてください。

## ビルド

Windows と .NET 10 SDK が必要です。

```
dotnet publish src/RadioNoise.App -c Release -r win-x64 -o publish/WindowsNoise
```

インストーラーを作るには [Inno Setup 6](https://jrsoftware.org/isinfo.php) も必要です。

```
./tools/build-installer.ps1 -Source publish/WindowsNoise -OutDir publish-installer
```

信号処理とコマンドライン版は Linux や macOS でも動きます。

```
dotnet test tests/RadioNoise.Dsp.Tests -c Release
dotnet run --project src/RadioNoise.Cli -c Release -- presets
dotnet run --project src/RadioNoise.Cli -c Release -- process --in voice.wav --out result.wav --preset vehicle
dotnet run --project src/RadioNoise.Cli -c Release -- bench
```

| フォルダー | 内容 |
|---|---|
| `src/RadioNoise.Dsp` | 信号処理、プリセット、設定(OS に依存しない) |
| `src/RadioNoise.Audio` | WASAPI の入出力、キー入力の監視、通知領域のアイコン |
| `src/RadioNoise.App` | WinUI 3 の画面 |
| `src/RadioNoise.Cli` | WAV ファイルの処理と負荷の計測 |

他局の声の文は [docs/spec/radio-phrases.json](docs/spec/radio-phrases.json) にあります。変えたら `tools/generate-phrases.sh`(準備はファイルの先頭を参照)で音声を作り直します。

## 他局の声のライセンス

`assets/phrases` の音声は、[Style-Bert-VITS2](https://github.com/litagin02/Style-Bert-VITS2) と [Style-Bert-VITS2 JVNV コーパスモデル](https://huggingface.co/litagin/style_bert_vits2_jvnv)(litagin)で合成し、音量などを調整したものです。モデルの学習には [JVNV コーパス](https://sites.google.com/site/shinnosuketakamichi/research-topics/jvnv_corpus)(Detai Xin ほか)が使われています。音声のライセンスは、モデルと同じ [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/deed.ja) です。詳しくは [LICENSE.txt](assets/phrases/LICENSE.txt) を見てください。

## 文書

- [仕様書](docs/spec/specification.md)
- [無線ノイズの原因と音の特徴(調査)](docs/research/radio-noise-causes.md)
- [仮想マイクの登録方法(調査)](docs/research/virtual-microphone.md)
