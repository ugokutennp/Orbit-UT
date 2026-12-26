# Orbit UT の使い方

[ダウンロードと初期設定に戻る](README.md)

## 5つの画面

### Trackers

各行を押すと機器の詳細が開きます。「Find」は LED の点滅、「Power off」はその1台、「Power off all」は接続中の全台が対象です。対象が特定できない場合は操作できません。**個別・一括の電源オフは実機未検証です。** ログで切断になっても、本体の LED で電源を確認してください。

### Live

- ローカルの TrackerNamedPipe に一時接続し、HTCサーバーから最大5台の位置と姿勢を受け取ります。SteamVRを起動する処理はありません。別のページに移ると購読を終了し、最小化やトレイへの格納時にもGPUリソースを解放します。750 msを超えたサンプルは除外します。未公開APIのため、将来の互換性は保証できません。
- HTCドライバーに付属するモデルとテクスチャをローカルで読みます。配布物にHTCの素材は含みません。描画はDirect3D 11とWinUI 3のSwapChainPanelを使用し、60 fpsを目標にします。表示中のfpsは描画処理に成功した回数を毎秒集計しています。
- モデルの倍率は実寸比の1×に固定しています。ホイールで視点を前後に移動できます。Fit all で全台を収め、Top で真上から確認できます。デモは `Orbit.exe --demo --live` で起動します。
- 床に1台置いて **Set floor** を押すと、その瞬間に追跡中の最も低いトラッカーの位置にグリッドを固定します。高さの基準はトラッカーが報告した座標で、本体の厚みは補正しません。基準にした番号を左下に表示します。ボタンをもう一度押すと設定し直せます。視点変更、Fit all、タブ移動、最小化でも維持します。アプリやトラッカーサーバーを再起動したとき、マップ設定を開いたときに解除します。HTCやSteamVRの設定は変更しません。
- 設定前の Reference grid は奥行きの目安です。カメラを初期化した時点で、一番低いトラッカーの11.5〜26 cm下に置きます。左下の m 表示は格子の間隔です。

### Pairing

製品画像と機器名が表示されている枠は登録済みです。緑の `Connected` は接続中、`Offline` は登録を残したまま未接続、`Available` は確認できた空き枠です。ドングルの枠順とトラッカーの表示番号が異なることがあります。登録情報が不確かな場合は空き枠を推測しません。製品画像はインストール済みの VIVE Hub の Icon_OET.png をローカルで読み込みます。画像は配布物には含めず、見つからない場合は番号を表示します。各トラッカーを選ぶと詳細が開きます。LED を点滅させるには「Trackers」に戻り、対象の行の「Find」を押します。

VIVE Hub を使わずに、ドングルの空き1枠に1台ずつ追加する非公式の試験機能です。**実機未検証です。** 受付を開始してから60秒以内に、追加するトラッカーの電源を入れ、電源ボタンを2秒長押しします。青い点滅が始まったら登録結果を待ちます。別の画面に移ると受付を中止します。成立した登録は残ります。既存のペアリングを削除する機能はありません。うまくいかない場合は Orbit UT を終了し、[HTC のペアリング手順](https://www.vive.com/jp/support/ultimate-tracker/category_howto/pairing-ultimate-tracker-with-the-dongle.html)を利用してください。

### Tracking map

- **Scan USB** は接続した1台の既存診断だけを読みます。HTC付属のADBでレポートを一時コピーし、`System.Formats.Tar` と Windows の `winsqlite3` で有効な点群・キーフレーム・重力を抽出します。画像DBを開かず、読み取り後に一時コピーを削除します。複数のマップがあれば単体の `map_番号.db` を指定します。既存の `.tgz` も開けます。
- **Create fresh report** は確認後に限りHTCの診断を起動します。追跡中断やデバッグログ設定の変更、過去の診断の置換があり得ます。生成に数分かかり、PC側で中止しても生成が続く場合があります。部屋の画像や機器情報が含まれ得るため診断の共有は控えてください。USBの実装は[診断の実機調査](https://github.com/uzugu/vive-ultimate-linux/blob/main/docs/re/vivehub-map-format.md)を参考にしています。
- 保存マップを表示したまま別のタブに切り替えられます。Live は独立した空間で表示します。
- **PC scan quality** はHTCが最後に保存した8区画の品質と日時を読みます。過去14日以内のログで追跡成功を確認できた直近のセッションだけを集計します。記録のない同期を0秒とみなしません。点群の色は観測回数を表し、測定誤差を示すものではありません。4万点超では描画を間引き、集計には全件を使います。
- **動作確認** は `Orbit.exe --demo --map` から行えます。通常のデモは機器へのアクセスを行いません。操作と制限は[はじめに.txt](はじめに.txt)も参照してください。

現在のマスター（マップの共有元）と同期状況を表示します。マスターは HTC サーバーが自動選出します。

ドングルとペアリング済みの機器を1台以上接続して「Open setup」を押します。確認後、HTC のマップ設定アプリ（ViveUTTrackerSetup 内の tracker_setup.exe）を直接起動します。VIVE Hub は起動しません。セットアップ中は Orbit UT を開いたままにしてください。終了、電源オフ、Find、ペアリングはセットアップを閉じるまで保留します。機器操作は自動で再実行しません。

**現在のマップを保つには、点滅しているトラッカーの電源ボタンを押さず、最初の画面でセットアップを閉じてください。** ボタンを押して作成に進むと、現在のマップが置き換わる可能性があります。スキャンと保存は HTC の画面で操作します。この経路は Tracker サーバー 1.2.7 と HTC Setup 1.0.12.0 で初期画面の表示・機器認識・作成前の終了まで確認し、スキャンや保存は試していません。直接起動できない場合は Orbit UT を終了して [HTC の公式手順](https://www.vive.com/jp/support/ultimate-tracker/category_howto/creating-a-tracking-map.html)を利用してください。

### Settings

テーマ、アクリル、常に手前、サーバーの自動起動、通知領域への格納、シリアル番号末尾の表示を設定します。表示を有効にすると、末尾4文字を一覧では機器名の隣、ペアリング画面では機器名の下に表示します。詳細画面では先頭にシリアル番号全体を表示します。[電源周波数（50 / 60 Hz）と自動スリープ](https://www.vive.com/jp/support/ultimate-tracker/category_howto/setting-power-frequency-and-auto-sleep-options.html)は、VIVE Hub を閉じて「Save」を押したときに変更を保存し、次のサーバー起動から反映します。

## 動作とデータ

- **サーバー** — 通常は HTC の `ViveTrackerServer.exe` だけを起動します。VIVE Hub や別のサーバーが起動していれば二重起動しません。Orbit UT が親のサーバーは終了時に連動して停止します。外部プロセスの強制終了は行いません。
- **状態** — `%ProgramData%\HTC\ViveSoftware\ViveUltimateTracker` 内の登録情報とサーバー、ドングルのログを読みます。記録の遅延で古い表示が残ることがあります。「Connected · No pose」は有効な位置姿勢を確認できない状態、「—」は電池情報が未取得の状態です。
- **保存先** — 同フォルダーの `config\Config.ini` は JSON 形式です。トラッカー設定の保存時に他の項目を保持し、変更前のファイルを `Config.ini.orbit.bak` に残します。読み取り後に内容が変わった場合は保存を中止します。Orbit UT の設定は `%LOCALAPPDATA%\OrbitTracker\settings.json` に保存します。これらのファイルや個人のログは公開しないでください。
- **制限** — HTC の更新で互換性が失われる場合があります。ファームウェア更新は Orbit UT を終了して公式ツールで行います。空間キャリブレーションと OSC 送信には対応していません。Orbit UT はログを外部に送信しません。

## ソースからビルド

Windows x64、.NET 10 SDK、PowerShell 7.2 以降、Visual Studio 2022 の C++ x64 ビルドツールと Windows SDK（fxc を含む）が必要です。ビルドは一般ユーザー権限で実行します。初回の復元には NuGet.org に接続します。描画ライブラリは tools/Build-Scene.ps1 で自動ビルドします。

```powershell
.\build.ps1
.\artifacts\Orbit-UT-win-x64\Orbit.exe --demo
```

ビルドスクリプトはロックファイルを使って復元し、合成データによるテストを実行した後、.NET と Windows App SDK のランタイムを同梱した x64 フォルダーを作成します。再ビルド時は空の出力先を指定できます。

```powershell
.\build.ps1 -Destination .\artifacts\second-build
dotnet run --project tests\Orbit.Core.Tests -c Release
```

`Orbit.slnx` には WinUI アプリ、状態取得ライブラリ、テストが含まれます。テストの通常実行では機器を操作しません。稼働中の端末の集計結果を確認するには `dotnet run --project tests\Orbit.Core.Tests -c Release -- --live` を使います。

アプリアイコンの原本は `tools/Orbit.svg` です。[Microsoft のアプリ アイコンのデザイン](https://learn.microsoft.com/ja-jp/windows/apps/design/iconography/app-icon-design) を参考に、48 × 48 のグリッドで描いたレーダーです。通常のビルドでは同梱の PNG と ICO を使います。アイコンを変更する場合は、Inkscape をインストールした Windows で PowerShell 7.2 以降から `./tools/RenderIcon.ps1` を実行します。標準以外の場所にインストールした場合は `-Inkscape` で `inkscape.com` のパスを指定します。タイトルバー用の透過 PNG と、16～256 px の15サイズを格納した ICO が更新されます。

## 実装の参考資料

実装の参考資料は [Windows の HID レポート](https://learn.microsoft.com/windows-hardware/drivers/ddi/hidsdi/nf-hidsdi-hidd_setfeature)、[ドングルの送信形式](https://github.com/neon-izm/ViveUltimateTrackerWithoutHmdUnity/blob/main/Assets/ViveUltimateTrackerStandalone/Runtime/Scripts/IO/DongleHidClient.cs)、[機器別の電源制御](https://github.com/mgschwan/ViveUltimateTrackerMobile/blob/main/android/app/src/main/java/io/xrworkout/htctrackerdongle/HidBridge.java)、[識別コマンド](https://github.com/citrand/Vive_Ultimate_tracker_Wifi_Solution/blob/main/server/utk_keepalive_server.py)です。非公式の実装で、HTC による互換性保証はありません。

新規ペアリングの設計は [OpenUT の調査資料](https://github.com/Rytaryu/OpenUT/blob/main/docs/design/k5-pairing.md#L142-L154)と[ドングルの状態レポート](https://github.com/Rytaryu/OpenUT/blob/main/crates/openut-dongle/src/decode/rf_status.rs)を参考にしています。
