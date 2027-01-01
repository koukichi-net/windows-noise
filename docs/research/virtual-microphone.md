# 仮想マイク(仮想入力デバイス)の登録方法

調査日: 2027-01-01

このアプリは、実マイクの音声に無線ノイズを混ぜた結果を、Discord などのボイスチャットアプリから「マイク」として選べるようにする必要がある。この文書は、その実現方法を比較し、推奨する方式をまとめる。

## 結論

1. Windows には、アプリ(ユーザーモード)だけで録音デバイスを登録する公式 API がない。録音デバイスの一覧に出すには、カーネルモードのオーディオドライバーが必ず必要になる。
2. 最初の版は、既存の仮想オーディオケーブルである VB-CABLE を使う。アプリは加工後の音声を再生デバイス「CABLE Input」へ WASAPI で書き込み、ボイスチャットアプリは録音デバイス「CABLE Output」をマイクとして選ぶ。
3. アプリ側は「任意の再生デバイスへ書き込む」という形で作る。こうしておけば、将来自作の仮想ドライバーへ置き換えても、アプリの音声処理は変えずに済む。
4. 自作ドライバーは、配布に EV コード署名証明書と Microsoft のハードウェア開発者プログラムへの登録が必要になる。費用と手続きが大きいので、後の段階の選択肢とする。

## 前提: なぜドライバーが必要か

Windows の録音デバイス(オーディオエンドポイント)は、カーネルモードのオーディオドライバーが公開する KS フィルターから作られる。カメラには Windows 11 で `MFCreateVirtualCamera` というユーザーモードの API が追加されたが、マイクに相当する API は見つからなかった。Microsoft Q&A でも、仮想の入出力デバイスを作りたいという質問には WDM オーディオドライバーの開発が案内されている。

新しいオーディオドライバーの枠組みである ACX も、KMDF(カーネルモード)専用である。Microsoft の文書は、遅延を避けるために UMDF(ユーザーモード)を使わないと明記している。

## 方式の比較

| 方式 | 利用者の手間 | 開発の手間 | 費用 | 評価 |
|---|---|---|---|---|
| A. VB-CABLE を使う | ドライバーのインストールが1回 | 小さい(WASAPI の出力だけ) | 条件を満たせば無料 | 最初の版で採用 |
| B. 仮想ドライバーを自作する | アプリのインストーラーに含められる | 大きい(カーネルドライバー) | EV 証明書が年に数万円以上 | 後の段階の選択肢 |
| C. 商用のドライバー SDK を使う | B と同じ | 中くらい | 見積もりが必要 | 商用化するなら検討 |
| D. APO(音声処理オブジェクト) | 小さい | 大きい | B と同じ署名が必要 | 採用しない |
| E. テスト署名のオープンソースドライバー | テストモードへの切り替えが必要 | 小さい | 無料 | 開発中の検証だけ |

### A. VB-CABLE を使う(推奨)

VB-CABLE は、再生デバイス「CABLE Input (VB-Audio Virtual Cable)」と録音デバイス「CABLE Output (VB-Audio Virtual Cable)」の組を追加する。再生側へ書き込んだ音が、そのまま録音側から出てくる。署名済みのドライバーなので、利用者はテストモードにする必要がない。

音声の流れは次のとおり。

```
実マイク → [このアプリ: WASAPI で録音 → ノイズ合成] → WASAPI で再生 → CABLE Input
                                                                          ↓ (ドライバー内でループ)
                                    Discord など ← マイクとして選択 ← CABLE Output
```

ライセンスは次のとおり。VB-Audio のライセンスのページによる。

- VB-CABLE はドネーションウェアで、無料で使える。
- フリーウェアや商用アプリに「そのまま」同梱し、インストーラーへ組み込んでサイレントインストールすることが認められている。
- その条件は、利用者が VB-CABLE を VB-Audio の製品だと分かり、寄付できることである。文書、インストーラー、ウェブサイト、アプリのいずれかに、出所(www.vb-cable.com)と「VB-CABLE はドネーションウェアである」ことを書く。
- 利用者が VB-CABLE だと分からない形で企業などに配る場合は、配布者がライセンスを買う(100本で1本あたり 3.61 EUR)。
- VB-CABLE A+B と C+D は同梱できない。

短所は次のとおり。

- デバイス名が「CABLE Output」になり、アプリ独自の名前にできない。
- 利用者がすでに VB-CABLE を別の用途で使っていると、音が混ざる。
- 再生デバイスの一覧にも「CABLE Input」が出る。利用者がこれを既定の再生デバイスにすると、PC の音がすべてマイクへ流れる。

VoiceMeeter や Virtual Audio Cable(有料)も同じ仕組みなので、方式 A の実装はそのまま対応できる。

### B. 仮想ドライバーを自作する

Microsoft の Windows-driver-samples にある SimpleAudioSample が出発点になる。ハードウェアを持たない仮想オーディオデバイスで、スピーカーとマイクアレイの2つを公開する。これを次のように変える。

- 録音エンドポイントを「Radio Noise Mic」のような独自の名前にする。
- 再生側に書かれた音を録音側へ渡すループバックを、ドライバー内に作る。再生側を一覧から隠すことも検討できる。
- アプリからドライバーへ音声を渡す方法は、方式 A と同じく再生エンドポイントへの WASAPI 書き込みにする。専用の IOCTL を作るより単純で、アプリのコードを共有できる。

配布するには、次の署名の手続きが必要になる。

1. EV コード署名証明書を買う。通常の(OV)証明書や Azure Trusted Signing は使えない。2026年4月の Microsoft Q&A で、モデレーターが「EV 証明書が唯一の方法」と答えている。
2. Windows ハードウェア開発者プログラムに登録し、Partner Center のハードウェアダッシュボードを使えるようにする。
3. ドライバーを CAB にまとめて EV 証明書で署名し、構成証明署名(attestation signing)を申請する。Microsoft が署名し直したものを配布する。
4. 構成証明署名のドライバーは Windows Update では配れない。アプリのインストーラーに含めて配る。

EV 証明書は法人や個人事業主などの実在確認が必要になることが多い。個人で取れるかどうかは認証局ごとに違うので、この点は未確認である。

署名なしで開発中に動かすには、`bcdedit /set testsigning on` でテストモードにして再起動し、`devcon install SimpleAudioSample.inf Root\SimpleAudioSample` でインストールする。

### C. 商用のドライバー SDK を使う

Thesycon の TVirtAudio は、仮想の入出力デバイスを作る SDK である。アプリはユーザーモードの専用 API から、仮想入力デバイスへ音声を渡せる。Windows 10(1803 以降)と Windows 11、arm64 に対応する。価格は問い合わせが必要で、評価版は90日で止まる。署名の扱いはウェブページに書かれていない。

### D. APO(音声処理オブジェクト)

APO は、既存のマイクのエンドポイントに音声処理を差し込む仕組みである。新しいデバイスは増えず、実マイクを使うすべてのアプリにノイズが乗る。次の理由で採用しない。

- Microsoft の指針では、APO は特定のオーディオデバイスのドライバーパッケージと一緒に入れるものとされている。他社のマイクへ後付けするのは指針に反する。
- 保護された音声エンジン(audiodg)が信頼しない APO は読み込まれないので、結局ドライバーと同じ署名が必要になる。
- 送信の開始や終了に合わせた制御を、アプリから APO へ渡す仕組みが別に必要になる。

### E. テスト署名のオープンソースドライバー

VirtualDrivers/Virtual-Audio-Driver は、仮想スピーカーと仮想マイクを追加する MIT ライセンスのドライバーである。現時点ではベータ版で、テスト署名モードが必要と書かれており、署名済みのリリースは確認できなかった。利用者にテストモードを求めることになるので、配布には向かない。方式 B を試作するときの参考にはなる。

## 実装への要求(方式 A)

実装スレッドが使う前提で、アプリに必要なことをまとめる。

### 出力デバイス

- 出力先は `IMMDeviceEnumerator` で列挙した再生エンドポイントから選ぶ。設定画面に「仮想マイクの出力先」という選択肢を置く。
- 初回起動時は、名前に「CABLE Input」を含む再生エンドポイントを探して自動で選ぶ。
- 見つからないときは、VB-CABLE のインストールを案内する画面を出す。ここに出所(www.vb-cable.com)と、ドネーションウェアである旨を書く。
- 設定にはエンドポイント ID を保存する。名前は言語や番号で変わるので使わない。
- デバイスの追加と削除は `IMMNotificationClient` で受け取り、出力先がなくなったら停止して利用者に知らせる。

### 音声の入出力

- 入力と出力はどちらも WASAPI の共有モードで、イベント駆動にする。
- 内部の形式は 48 kHz、32 ビット浮動小数点、モノラルにする。ボイスチャットはモノラルで足りる。出力するときにデバイスの形式へ合わせる。
- 実マイクと仮想ケーブルはクロックが別なので、長く動かすとサンプル数が少しずつずれる。入力と出力の間にリングバッファーを置き、残量を見て再サンプリングの比率を微調整する。これがないと、数十分で音切れか遅延の増加が起きる。
- 遅延は全体で 40 ms 以下を目標にする。
- 実マイクが既定のデバイスのとき、既定のデバイスの変更に追従する。

### 利用者への案内

アプリ内の手引きに次のことを書く。

- ボイスチャットアプリの入力デバイスに「CABLE Output」を選ぶ。
- ボイスチャットアプリのノイズ抑制、エコー除去、自動音量調整を切る。Discord の Krisp などが有効だと、混ぜた無線ノイズが消されてしまう。
- 「CABLE Input」を Windows の既定の再生デバイスにしない。
- 自分の声を確認したいときは、アプリ内のモニター機能を使う。モニターは別の再生デバイスへ出す。

### インストール

- WinUI 3 アプリを MSIX で配る場合、MSIX にはカーネルドライバーを含められない。VB-CABLE は別のインストーラーで入れる。
- 最初の版は、VB-CABLE を同梱せず、公式サイトからのインストールを案内する形が最も単純で、ライセンスの条件も満たしやすい。
- 同梱する場合は、管理者権限で動くインストーラーから VB-CABLE のセットアップを起動する。サイレントインストールの引数は、実装時に VB-Audio の文書で確認する。

### 将来の置き換え

音声の出力部分は「再生エンドポイントへ書き込む」というインターフェースの後ろに置く。方式 B の自作ドライバーができたら、自動選択の対象に自作ドライバーの再生エンドポイントを加えるだけで切り替えられる。

## 未確認の点

- EV 証明書を個人で取得できるかどうか。方式 B へ進むと決めたときに認証局へ確認する。
- VB-CABLE のサイレントインストールの引数。
- 方式 A の遅延の実測値。実装後に測る。

## 出典

- [Create virtual audio input/output devices like VAC on windows platform? (Microsoft Q&A)](https://learn.microsoft.com/en-us/answers/a/144545)
- [ACX audio class extensions overview](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/acx-audio-class-extensions-overview)
- [Simple Audio Sample Device Driver](https://learn.microsoft.com/en-us/samples/microsoft/windows-driver-samples/simple-audio-sample-device-driver)
- [Attestation sign Windows drivers](https://learn.microsoft.com/windows-hardware/drivers/dashboard/code-signing-attestation)
- [How to submit a virtual audio driver to Microsoft Store? (Microsoft Q&A)](https://learn.microsoft.com/en-us/answers/questions/5688020/how-to-submit-a-virtual-audio-driver-to-microsoft)
- [Hardware Program Verification using Azure's Trusted Signing (Microsoft Q&A)](https://learn.microsoft.com/en-us/answers/questions/5866910/hardware-program-verification-using-azures-trusted)
- [MFCreateVirtualCamera function](https://learn.microsoft.com/en-us/windows/win32/api/mfvirtualcamera/nf-mfvirtualcamera-mfcreatevirtualcamera)
- [VB-Audio Licensing](https://vb-audio.com/Services/licensing.htm)
- [VB-CABLE](https://vb-audio.com/Cable/)
- [TVirtAudio (Thesycon)](https://thesycon.de/eng/virtual_audiodriver.shtml)
- [VirtualDrivers/Virtual-Audio-Driver](https://github.com/VirtualDrivers/Virtual-Audio-Driver)
- [APO Signing and Installation (OSR)](https://community.osr.com/t/apo-signing-and-installation/55812)
