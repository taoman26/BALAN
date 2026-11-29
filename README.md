# BALAN

**B**alance Board **A**ssisted **L**earning **A**nd **N**avigation

Wii Balance Board を「足で速度を制御する巡航スクロール」に使う常駐アプリ(Windows / Linux)。座って、足でボードの隅を踏んで操作する。

BALAN には **Scroll Mode が 2 つ**あります(画面の Scroll Mode で切り替え。設定は保存され、既定は Vertical)。

### Vertical モード(既定)— 巡航スクロール

![Vertical](docs/screenshot_main.png)

> **右足で進む。左足で止まる。**

- 右足: **TR = 上スクロール / BR = 下スクロール**(荷重が大きい方が勝つ)。2 kg 未満は無反応、2〜3 kg Slow、3〜4 kg Medium、4 kg 以上 Fast。速度はなめらかなカーブで上がる
- 左足: **TL または BL が 5 kg 以上でブレーキ(既定。画面で調整可)**(アクセルより優先)
- 何も踏まなければ停止。センサー途絶・切断でも停止

### Horizontal モード — 左右スクロール(チルトホイール)

![Horizontal](docs/screenshot_horizontal.png)

> **右足で右へ。左足で左へ。**

- 右足: **TR または BR = 右スクロール**(大きい方)
- 左足: **TL または BL = 左スクロール**(大きい方)
- 速度は Vertical と同じ(2 kg 未満は無反応、2〜3 kg Slow、3〜4 kg Medium、4 kg 以上 Fast。なめらかなカーブ)
- ブレーキはなし。足を離せば止まる。センサー途絶・切断でも停止

- 設計・モック・リスク: [docs/DESIGN.md](docs/DESIGN.md)

## 使い方

```
dotnet run --project src/BALAN.App                 # 実機(Windows)
dotnet run --project src/BALAN.App -- --simulate   # 模擬ボードで画面と巡航を確認
```

1. Connect を押し、ボードの赤い SYNC ボタン(電池ボックス内)を押す
2. 足をボードに載せた状態(押さずに)で **Calibrate**(無操作時の荷重を 0 kg にする)
3. 右足で TR / BR を踏むと上 / 下にスクロール、左足で TL / BL を踏むとブレーキ
4. 設定の **Scroll Mode** で方式を選べます(次回起動時も保持)。トレイの右クリックメニューの「Scroll Mode: …」(現在のモードを表示)をクリックしても、Vertical ⇄ Horizontal を切り替えられます
   - **Vertical**(既定): 上記の巡航スクロール
   - **Horizontal**: チルトホイール的な左右スクロール。右足(TR / BR)= 右、左足(TL / BL)= 左。ブレーキは使わず、離せば停止。荷重 → 速度の計算は Vertical と共通
5. ウィンドウを閉じる/最小化するとトレイに常駐(終了はトレイメニューの Exit)

二重起動はできません。既に起動している場合、2 つ目は何も表示せずに終了します(トレイに常駐しているものを使ってください)。

起動オプション: `--simulate` `--minimized` `--no-tray` `--no-autoconnect`

### Linux

Windows・Linux とも実機の Balance Board で動作確認済み。

スクロールは uinput の仮想マウス、接続は BlueZ(`bluetoothctl`)で探索して L2CAP で直結する(KUNAI と同じ方式)。初回だけ権限の設定が必要:

```
sudo cp tools/linux/99-balan.rules /etc/udev/rules.d/
sudo udevadm control --reload-rules && sudo udevadm trigger
sudo usermod -aG input "$USER"     # ログインし直す
sudo modprobe uinput
```

その後は Windows と同じ(Connect → SYNC ボタン)。

**注意:** ボードが他の端末(Windows など)とペアリングされていると、接続できません。その場合は、先に相手側でペアリングを解除してください(KUNAI と同じ挙動です)。権限が無いときは、フッターに設定手順つきのエラーが出る。トレイは環境に合わせて XEmbed(Xfce など)→ StatusNotifierItem(KDE・GNOME の拡張・Enlightenment など。BALAN 自前の実装で、メニューはトレイ側が表示する)の順に自動選択し、どちらも無ければ常駐しない(閉じるボタンで終了)。`BALAN_TRAY=xembed|sni|none` で指定できる。選ばれた方式と経過はログ(`~/.config/BALAN/balan.log`)に `XEmbed: ...` / `SNI: ...` / `System tray: ...` と記録される。Xfce でアイコンが出ないときは、パネルに「通知領域(Status Tray Plugin)」があるか、その設定で「balan」が非表示になっていないかを確認する。Enlightenment 0.25 のトレイは SNI 方式のみで、シェルフに「Systray」ガジェットが必要。なお Enlightenment では、ウィンドウの最小化はトレイに隠れず通常の最小化になる(Enlightenment が最小化をアプリに伝えないため)。トレイに隠すときは、閉じるボタンか画面の「Minimize to tray」を使う。

## 開発

```
dotnet build
dotnet test                       # 103 件。実機・OS 不要
python3 docs/gen_mock.py          # UI モック再生成
```

.NET 10 / Avalonia 11 / ReactiveUI。構成は `src/BALAN.{Core,Device,Input,UI,App}`(KUNAI と同じく Core が最内層)。

## ライセンス

MIT License(Copyright (c) 2026 Michihiko Mikami)。[LICENSE](LICENSE) を参照。
