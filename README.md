<img src="src/Orbit/Assets/Orbit.png" width="80" alt="">

# Orbit UT

VIVE Ultimate Tracker の接続、電池、位置、マップの同期をひとつのウィンドウで確認できる Windows 11 x64 向けの非公式アプリです。インストール済みの HTC トラッカーサービスを利用するため、VIVE Hub を起動せずに使えます。画面は英語です。

**[Windows 版をダウンロード](https://github.com/ugokutennp/Orbit-UT/releases/download/v0.5.0/Orbit-UT-0.5.0-win-x64.zip)**　·　[リリース一覧](https://github.com/ugokutennp/Orbit-UT/releases)　·　[使い方](GUIDE.ja.md)　·　[English](#english)

> [!WARNING]
> **アプリを終了すると、接続中のトラッカー全台に電源オフを指示します。** 通常はウィンドウの × でも終了します。プレイ中は最小化するか、Settings で **Minimize to the system tray on close** を有効にして保存してください。

## 最初の起動

1. [HTC の Windows 版セットアップ](https://www.vive.com/jp/setup/vive-ultimate-tracker/)からトラッカーサービスとドライバーをインストールします。動作確認にはサービス 1.2.7 ベータ版を使用しました。
2. VIVE Hub を閉じ、VIVE ワイヤレスドングルを接続します。
3. 上記の Windows 版 ZIP をすべて展開して、フォルダー内の **Orbit.exe** を起動します。.NET と Windows App SDK は同梱済みです。初回のプレリリースにはコード署名がありません。
4. 登録済みのトラッカーの電源を入れ、**Trackers** で状態を確認します。SteamVR を使ってプレイするときは、別途起動してください。

## できること

| 画面 | 使い方 |
| --- | --- |
| **Trackers** | 接続、電池、追跡状態を確認します。Find で LED を点滅させ、端末を見分けられます。個別・一括で電源を切れます。 |
| **Live** | 最大5台の位置と向きを実寸比で表示します。SteamVR は不要です。描画の目標は 60 fps で、画面には実測値を表示します。 |
| **Pairing** | 登録済みの端末と空き枠を確認します。新規ペアリングは実機未検証の試験機能です。 |
| **Tracking map** | マスターと同期状況を確認し、保存した点群や PC 側のスキャン品質を調べます。マップを作り直すときは HTC のセットアップを開けます。 |
| **Settings** | テーマ、アクリル、通知領域への格納、電源周波数、自動スリープなどを設定します。 |

### Live で床を合わせる

追跡中のトラッカーを1台、床に置き、**Set floor** を押します。その瞬間に最も低いトラッカーが報告した高さを、表示上の床に固定します。左下に基準にした番号が表示されます。位置を変えてもう一度押すと設定し直せます。

- 本体の厚みは補正しません。設定前の格子は奥行きを見るための目安です。
- 視点の変更、タブ移動、最小化では高さを維持します。アプリやトラッカーサーバーの再起動、マップ設定の開始で解除します。
- 床の設定は Orbit UT の表示にだけ使います。SteamVR やゲーム内の床には影響しません。

## 注意点とプライバシー

- 非公式のインターフェイスを利用しているため、HTC のアップデートで動作が変わる可能性があります。ファームウェア更新には公式ツールを使用してください。
- **Scan USB** は既存の診断を読みます。**Create fresh report** では追跡が一時中断し、既存の診断やログ設定が変わる場合があります。**Open setup** からマップ作成に進むと現在のマップが置き換わることがあります。
- Orbit UT はトラッカーのログやマップを外部に送信しません。診断には室内画像や機器情報が含まれ得ます。**不具合の報告に診断ファイル、設定、ログ、シリアル番号を添付しないでください。**
- HTC のサービス、製品画像、3D モデルは配布物に含みません。モデルが見つからない場合は番号で位置を示します。

## ソースからビルド

Windows x64、.NET 10 SDK、PowerShell 7.2 以降、Visual Studio の C++ x64 ビルドツール、Windows SDK（fxc を含む）が必要です。リポジトリのルートで実行します。

```powershell
.\build.ps1
.\artifacts\Orbit-UT-win-x64\Orbit.exe --demo --live
```

ビルド時に自動テストを実行します。デモでは合成データを使います。[ビルドの詳細と実装の参考資料](GUIDE.ja.md#ソースからビルド)も参照してください。

## English

Orbit UT is an unofficial Windows 11 x64 companion for up to five VIVE Ultimate Trackers. Install [HTC's Windows tracker software](https://www.vive.com/us/setup/vive-ultimate-tracker/), close VIVE Hub, connect your dongle, extract the **win-x64 ZIP** from [Releases](https://github.com/ugokutennp/Orbit-UT/releases), and run **Orbit.exe**. This preview is unsigned.

**Exiting powers off all connected trackers.** Minimize the window or enable **Minimize to the system tray on close** in Settings before playing. To set the floor in Live, put one tracked device on the floor and select **Set floor**. This sets the display grid to the lowest current tracker position. It does not change SteamVR calibration. Pairing is experimental. Keep room scans, tracker logs and serial numbers private.

## License

Orbit UT の独自部分は [MIT License](LICENSE) で公開しています。[同梱ライブラリの利用条件](THIRD-PARTY.md)もご確認ください。Orbit UT は HTC および Valve の提供・認定製品ではありません。
