# ECU シミュレーター

製品 ECU の相手役を単独で実行します。SOME/IP ゲートウェイ、ホスト検査アプリ への依存はありません。このフォルダーを独立したワークスペースとして利用できます。

## ダミー製品の動きを Excel で作る

[入門書](docs/Start.md) で初回の通信を試したら、[製品定義の実習](docs/Product.md) に進みます。[単品の練習用ブック](samples/Products/Starter/Starter.xlsx) に設定ロックを追加し、書込み拒否と読出しを確認します。[完成例](samples/Products/Starter/LockLesson.xlsx) から試すこともできます。検査アプリとの接続は [通信 API 仕様書](docs/Specification.md) を参照してください。

## Ver.21 の画面操作

画面上部に製品と現在状態、下部に操作結果を表示する。中央のタブを切り替えても確認できる。表示が省略された場合はマウスを重ねる。

- **内部変数**　名前で検索し、必要な行の「監視」にチェックを入れる。検索欄を空にして「監視対象のみ」を選ぶと、選んだ変数をまとめて確認できる。監視対象は同じ定義の再読込や初期化では維持され、品番の切替や終了で解除される。
- **電圧入力**　ポートがある製品で表示される。数値は Enter または「適用」で反映し、未反映の入力は Esc で取り消せる。エラーは該当行で確認する。スライダーは即時反映。「適用」を右クリックすると最小・最大を選べる。
- **通信**　UART モニターと COM 通信を開ける。仮想 CAN と SOME/IP は必要な項目を展開する。
- **状態遷移図**　6 状態以上では「現在状態の前後」から開始する。周囲はスクロールで確認できる。「全体表示」で全状態に戻る。
- **定義変更**　Excel を原本として編集・保存する。「再読込」はファイルを読み直し、「初期化」は読込済みの定義で状態と値を戻す。どちらも実行前にホストの送信を止める。

## ソースから起動する

Windows で Visual Studio 2022 と .NET 8 SDK を用意し、`EcuSimulator.sln` を開きます。起動プロジェクトは `Ecu.Simulator` です。コマンドラインではこのフォルダーで次を実行します。

~~~powershell
dotnet build EcuSimulator.sln -c Release
dotnet test EcuSimulator.sln -c Release --no-build
dotnet run --project src/Ecu.Simulator -c Release -- --virtual-only
~~~

このリポジトリは Git の SHA-256 形式を使用します。Git クライアントが対応していない場合は GitHub の「Code」→「Download ZIP」からも取得できます。.NET 8 SDK でビルドするため、Directory.Build.props でビルド時の Git メタデータ取得を無効にしています。

## 初めて使う方へ

[オフラインガイド](docs/Guide.html) をブラウザーで開く。原稿は [入門書](docs/Start.md)、[設計書](docs/Design.md)、[仕様書](docs/Specification.md)。[初回通信用サンプル](samples/FirstRun/) は PowerShell クライアントと Postman コレクションを含む。サンプルの CMD は実行ファイルを同梱した Handbook ZIP 用。

配布用 ZIP を作る場合は、このフォルダーで .NET 8 SDK と PowerShell 7 を使い `./Build-Handbook.ps1` を実行する。HTML だけを更新する場合は `./Build-Handbook.ps1 -DocsOnly`。ZIP は out に生成される。展開後は Guide.html を参照する。

## 20　Excel でメンテナンスする

配布版の Products/Series から近い例をコピーして使う。Excel マクロや専用の編集画面は不要。編集前にファイルのコピーを残し、実行時は保存して Excel を閉じる。

| サンプル | 確認できること |
|---|---|
| StarterSeries.xlsx | UART の読み書きと検査ホストの要求。初回に推奨 |
| SharedSeries.xlsx | UART と CAN で同じ変数を使い、周期通知を送る |
| ChainSeries.xlsx | 複数マシン、親子状態、進入・退出、マシン間イベント |
| TimerSeries.xlsx | 起動時間と補正値の品番差分 |
| StreamSeries.xlsx | UART 通知の有無と応答の差分 |

### 最初に試す操作

1. StarterSeries.xlsx の「状態遷移」で 7 行目を確認する。Active で SetLevel を処理する行の E7 と F7 を両方クリアしても同じ動作になる。**次状態の空欄は現在の状態を維持、値の更新の空欄は Keep**。G 列の Reply / Reject / Silent は必須。内部変数の更新方法は別途「UART通信」の E 列で決まる。
2. 「UART通信」の C7 は「状態遷移」のイベントから、D7 は「内部変数」から候補を選べる。チャンネルは「UART設定」で定義する。値を変えずに選択してもよい。「ホスト通信」の C 列には UART通信 のイベントを指定する。
3. 「品番一覧」の A10 に好きな品番を入力し、B10 で「標準」を選ぶ。必要なら C10 に製品名を記入。保存して Excel を閉じる。
4. Start-Virtual.cmd を起動し、「定義を開く」→「品番・動作…」→「シリーズを開く」で保存したファイルを選ぶ。追加品番を選択して「この品番で初期化」。再編集時は再読込する。切替前に検査ホストからの送信を停止する。

### どのシートから入力するか

| 先に登録する場所 | 利用する場所 |
|---|---|
| 状態構成の状態名（階層・複数マシンを使う場合） | 状態遷移、電圧遷移、タイマー、アクション、通知 |
| 状態遷移のイベント | UART通信、CAN通信、タイマーの満了イベント、アクション、通知 |
| 内部変数の変数名 | UART通信、データ構造、自発送信、アクション |
| UART設定のチャンネル | UART通信、フレーム拡張、自発送信、ホスト通信 |
| UART通信のイベント | ホスト通信、タイマーの再始動イベント |

- プルダウンは元の列を直接参照する。重複するイベントや空行も候補に含まれる。候補があっても状態や引数の組合せ、型の適合は読込時に確認する。名前を変えた場合は参照先も更新する。
- 状態構成を使わない場合、状態遷移の現在状態を候補にし、新しい次状態も直接入力できる。親状態で次状態を省略した場合は現在の子状態を維持する。アクションの @Entry、@Exit、Emit の宛先マシンなども直接入力できる。
- 通信・遷移の必須項目の不足、変数名の重複、候補にない一部の参照先を赤で示す。入力支援の対象は原則 7～1006 行目。既存の入力規則は優先し、保護・テーブル形式のシートへの追加は省略する。入力値には固定値を使い、貼り付けは値のみ。行順に意味があるアクション、データ構造、タイマーなどを並べ替えない。
- 新規作成は「定義を開く」→「品番・動作…」→「単品から作成」で単品の XLSX を選び、新しい名前で保存。補助規則を付けたシリーズ原本ができる。元の単品には書き込まない。既存のブックを開いただけで規則が追加されることはない。
- シリーズ原本の形式は先頭 4 シートを持つ縦型に統一した。横型の読込・変換は廃止。単品で使う場合はそのまま開ける。「単品 Excel に保存」で選択品番の設定を反映し、管理用 4 シートを外して検査ホストに渡せる。ホスト用の要求や期待値は自動変更しない。

### 品番と動作の差分

品番一覧 C 列の製品名・備考、動作一覧 B 列の用途、動作差分 D 列の変更理由は任意。これらは実行データに含めない。品番や動作を並べ替える場合は備考も含めて行全体を選ぶ。

### 普段の作業

| したいこと | どこを編集するか |
|---|---|
| 既存と同じ動作の品番を追加 | 「品番一覧」に 1 行追加。A 列に品番を入力し B 列で動作を選ぶ |
| 同じ動作を使う全品番の設定を変える | 「動作差分」を動作で絞り、該当行の C 列だけ変更。項目がまだなければ 1 行追加 |
| 共通値に戻す | 差分の該当行を削除、または C 列だけクリア。0 は値として有効 |
| 独自の動作を追加 | 「動作一覧」の A 列に新しい名前を 1 行追加。「動作差分」に必要な項目を記入し、「品番一覧」で割り当てる |
| 全体の共通値を変える | 元のタイマー、内部変数、通信などのシートを編集。明示的に固定した差分は維持される |

**練習例**　TimerSeries.xlsx の CAM-02 と CAM-03 は「短時間起動」を共有する。CAM-03 だけを 900 ms に変え、補正値は 12 のままにする場合は次の手順を使う。

1. 動作一覧の A9 に「個別起動」を追加する。
2. 動作差分の 7～8 行の A～C 列を 9～10 行に値としてコピーし、次のように直す。動作同士の継承はないので残したい差分もコピーする。

| 動作 | 設定項目 | 設定値 |
|---|---|---|
| 個別起動 | Boot の時間 (ms) | 900 |
| 個別起動 | Offset の初期値 | 12 |

3. 品番一覧で CAM-03 の B 列を「個別起動」に変更。保存して Excel を閉じる。
4. Start-Virtual.cmd で起動し、「定義を開く」→「品番・動作…」→「シリーズを開く」でコピーを指定。CAM-02 は 500 ms、CAM-03 は 900 ms と表示されることを確認し、ホストの送信を止めてから「この品番で初期化」を押す。再編集後は「再読込」を使う。

### 入力と検証のルール

- 先頭 4 シートの 6 行目は見出し。7 行目以降は空行を挟んでもよい。並べ替えは行全体で行う。青は入力用、灰色は参照用。先頭ゼロのある品番や HEX は文字列として入力する。コピー時は入力規則を消さないよう値のみ貼り付ける。
- 「標準」は共通の動作で、動作一覧に残す。動作差分には登録しない。同じ動作と設定項目の組合せは 1 回まで。重複・必須項目の欠落などを赤で示す。候補と強調表示の初期範囲は 7～1006 行（作成時に多い場合は拡張）。範囲を超える場合は入力規則・フィルターを延長する。C# は範囲外の行も検証する。
- 「設定項目」は表示名と対象キーの対応表。通常は編集不要。表示名を変えたら動作差分の同じ名称も変更する。対象キーは元シートの名称に基づく。元シートに新しい変数などを増やした場合は「設定項目を探す」でキーを確認し、設定項目の A 列に名称、B 列にキーを追加する。C・D 列は参考情報。共通値は元シートだけで管理する。
- 動作差分の A・B 列と品番一覧の B 列はプルダウン。通知は「あり」「なし」、応答は元シートと同じ形式で記入する。例えば StreamSeries.xlsx の CAM-02 は UART1 の CountTick を「なし」、Alive の正常応答を「text:ACK」としている。通知の確認手順は次節を参照。

## 品番別に通知と応答を変更する

### 最初の確認（Excel の編集不要）

1. ZIP をすべて展開し、Start-Virtual.cmd を起動する。他のシミュレーターとホストは終了しておく。
2. 「定義を開く」→「品番・動作…」→「通知の練習用」で新しいファイル名（例 StreamSeries.xlsx）を指定する。「練習用を作成」は時間制御用なので区別する。
3. CAM-02 を選び、右側で「あり → なし」「text:PONG → text:ACK」を確認。「この品番で初期化」を押す。CAM-03 も同じ動作を共有する。
4. 同梱の Run-VariantHost.cmd を実行する。仮想 UART を通じて起動・応答・通知を確認し、約 4 秒で Variant demo completed. と表示される。実行中は他のクライアントから操作しない。
5. 「定義を開く」→「品番・動作…」から CAM-01 に切り替え、今度は Run-StreamHost.cmd を実行する。Stream demo completed. が出れば標準動作も確認できた。

| 項目 | CAM-01 | CAM-02、CAM-03 |
|---|---|---|
| UART1 の起動通知・変更通知 | READY、CHANGED | 同じ |
| UART1 の 250 ms 周期通知 | TICK | 送信なし |
| UART2 のバイナリ周期通知 | あり | あり |
| UART1 の PING 応答 | PONG | ACK |

### CAN の応答と周期通知の編集例

SharedSeries.xlsx の「動作差分」で 7 行目から次の 2 行を追加する。A・B 列はプルダウンで選択する。

| 動作 | 設定項目 | 設定値 |
|---|---|---|
| 派生1 | CAN通知 ／ CAN1 ／ Active ／ Pulse ／ 0x560 | なし |
| 派生1 | CAN正常 ／ CAN1 ／ Power | DA {value} |

CAM-02 で仮想 CAN1 の ID 0x360 に C0 01 を送ると 0x460 の応答は DA 01。標準の CAM-01 では D0 01。通知を無効にしても内部カウンターは動く。チャンネル、状態、イベント、送信 ID が同じ通知行は一緒に切り替わる。UART は送信 ID を使わない。応答が未定義の項目や同一チャンネルで複数の要求が同じイベントを使う項目には応答差分を作成しない。

### ホストから利用する場合

単品の書出しは新規保存。単品を編集しても原本には戻らない。書出し先も原本と同じ機密区分で扱う。

コマンド起動例（保存した原本のパスを指定）。品番は登録どおりに指定する。画面なしの場合は --headless を追加する。

~~~text
Ecu.Simulator.exe --virtual-only --table "C:\Work\Series.xlsx" --part CAM-02
~~~

## 16　進入・退出処理とマシン間の連携

Start-ChainDemo.cmd → Run-ChainHost481.cmd で電源・起動・通信の連携を試せます。[設計と操作手順](samples/Products/ChainDemo/Guide.html) にアクション表、State 参照、Emit、失敗時の挙動、REST API の例があります。配布版は Products/ChainDemo/Guide.html を開きます。

## 15　階層型ステートマシンと複数マシン

Start-MultiDemo.cmd → Run-MultiHost481.cmd で運転・通信の 2 マシンを実行します。[設計と操作手順](samples/Products/MultiDemo/Guide.html) に状態構成の追加方法、優先順位、タイマー、API とエンジン単体での使用例があります。配布版は Products/MultiDemo/Guide.html を開きます。

## 14　状態遷移図と仮入力

Start-Diagram.cmd → Run-TimerHost481.cmd の順で状態変化を確認できます。起動済みの場合は本体の「状態遷移図」、編集中は「図で確認」を使います。[操作ガイド](samples/StateMachine/Diagram.html) に仮入力と編集の手順があります。配布版ではルートの Diagram.html を開いてください。

## 13　CAN と UART の共有変数・周期送信

Start-SharedDemo.cmd → Run-SharedHost481.cmd の順で実行します。[操作ガイド](samples/Products/SharedDemo/Guide.html) に Excel の信号割付、状態に連動する周期通知とカウンタ、ホスト連携の手順があります。

## 12　状態遷移の編集と仮想 CAN

Start-CanDemo.cmd → Run-CanHost481.cmd でロックと解除を試せます。「その他」→「入力支援（単品・ひな形）…」→「状態遷移の編集…」で絞り込み、追加、複製、削除、別名保存ができます。[操作と通信仕様](samples/Products/CanDemo/Guide.html) に REST、Postman、.NET Framework 4.8.1 の例をまとめました。

## 11　変数と UART コマンドの追加

「その他」→「入力支援（単品・ひな形）…」→「変数とコマンドを追加…」から、新規 UInt8／Bool 変数と読出し・書込みを別名保存できます。[操作例](samples/Products/Starter/Guide.html) に沿って、同じ Excel をホストと ECU に指定します。

## 10　製品定義の入力支援

Start-Starter.cmd → Run-ExcelHost481.cmd から開始します。[製品定義の作成とホスト連携](samples/Products/Starter/Guide.html) に入力手順をまとめています。ホストの Excel 読込例は src/Shared/ExcelRequest.cs にあり、.NET Framework 4.8.1 と本体でソースを共有します。

## 09　仮想 UART モニターと再読込

ホスト同梱版の Start-Monitor.cmd → Run-PacketHost481.cmd で始めます。操作説明は配布版の QuickStart.html、ソース版の [初回接続ガイド](samples/Virtual/QuickStart.html) を参照してください。開発時は下記の起動引数に --monitor を追加します。

## 08　複数項目の一括送受信

ホスト同梱版は Start-PacketDemo.cmd を起動後、Run-PacketHost481.cmd を実行します。配布先の仕様書は Products/PacketDemo/Guide.html です。[Excel 製品定義](samples/Products/PacketDemo/Guide.html) と [ホスト側の解析例](tests/UartHost481/PacketSample.cs) を参照してください。

ホストは別ソリューション tests/UartHost481/UartHost481.sln を VS2022 の Release でビルドします（.NET Framework 4.8.1）。本体は .NET 8 です。

~~~powershell
dotnet run --project src/Ecu.Simulator -c Release -- --virtual-only --table "$PWD/samples/Products/PacketDemo/Packet.xlsx"
# 別ターミナルで実行
./tests/UartHost481/bin/Release/UartHost481.exe --packet
~~~

配布用の新規ビルドでは ./Publish.ps1 の出力 ZIP を ./Publish-Host481.ps1 -SimulatorZip に渡すと、4.8.1 ホスト同梱版を生成できます。

## 07　UART 周期通知・遅延・長さ・検査値

配布版は Start-StreamDemo.cmd を起動後に Run-StreamHost.cmd を実行します。仕様は Products/StreamDemo/Guide.html、ホスト実装は UartHost/HostGuide.html です。ソース版は [通知仕様と Excel](samples/Products/StreamDemo/Guide.html) と [ホスト受信処理](tests/UartHost/StreamingUartClient.cs) を参照します。

~~~powershell
dotnet run --project src/Ecu.Simulator -c Release -- --virtual-only --table "$PWD/samples/Products/StreamDemo/Stream.xlsx"
# 別ターミナル
dotnet run --project tests/UartHost -c Release -- --stream
~~~

## 06　条件式・時間制御

配布先で Start-TimerDemo.cmd を起動し、Idle になったら Run-TimerHost.cmd を実行します。説明書は Products/TimerDemo/Guide.html です。ソース版は [時間制御の説明書](samples/Products/TimerDemo/Guide.html) を参照してください。

~~~powershell
dotnet run --project src/Ecu.Simulator -c Release -- --virtual-only --table "$PWD/samples/Products/TimerDemo/Timed.xlsx"
# 別ターミナルで実行
dotnet run --project tests/UartHost -c Release -- --timed
~~~

## 05　Excel 製品定義と仮想 UART

配布版は Start-UartDemo.cmd で起動し、Active 表示後に Run-UartHost.cmd を実行します。UartHost/HostGuide.html がホスト接続仕様、Products/UartDemo/Guide.html が製品定義書です。開発用のソースは [実装仕様](tests/UartHost/HostGuide.html) と [Excel 編集手順](samples/Products/UartDemo/Guide.html) を参照します。

~~~powershell
dotnet run --project src/Ecu.Simulator -c Release -- --virtual-only --table "$PWD/samples/Products/UartDemo/EcuModel.xlsx"
# 別ターミナルから実行します
dotnet run --project tests/UartHost -c Release
~~~

## 仮想通信 04

配布版は Start-Virtual.cmd → 「通信」→「仮想通信を開く」で机上試験を開始します。ホスト専用 DLL は不要です。配布版は [操作と API 仕様](Virtual/Guide.html)、ソース版は [設計と試験手順](samples/Virtual/Guide.html) を参照します。

~~~powershell
dotnet run --project src/Ecu.Simulator -c Release -- --virtual-only
# 別ターミナルから接続します。値の書き込みと初期化を行います。
dotnet run --project tests/VirtualHost -c Release -- 51000
~~~

サーバーは .NET 8 の ASP.NET Core をプロセス内で使用します。配布版にはランタイムを同梱します。通常起動では従来の UDP に加えて仮想通信も有効です。

## UART 通信

「通信」→「COM 通信…」でテキスト、バイナリ、混在を選択します。未接続で「要求 HEX を作成」→「模擬受信」を試せます。配布版は [UART 操作ガイド](Uart/Guide.html)、ソース版は [設定と通信例](samples/Uart/Guide.html) を参照してください。製品別 JSON がフレームとコマンド、Excel が ECU 状態遷移を担当します。COM 接続は GUI 専用で、自動では開始しません。

.NET 8 の初回ビルドでは NuGet から System.IO.Ports 8.0.0 などを復元します。通常のテストには COM ポートは不要です。任意の接続試験では、専用の仮想 COM ペアを用意し、次の COM10 と COM11 をその番号に置き換えます。試験用データを送るため実機のポートを指定しないでください。

~~~powershell
dotnet run --project tests/Ecu.UiSmoke -c Release -- main.png uart.png --virtual-pair COM10 COM11
~~~

## 仮想電圧入力

「定義を開く」→「サンプルを読み込む」→「電圧サンプル」で Power.xlsx を読み込みます。BATT を 12.5 V にすると Standby、ACC を 12 V にすると Active、BATT を 0 V にすると Off です。ゲートウェイは不要です。ポートと遷移条件を編集するには Power.xlsx をコピーして「定義を開く」→「Excel を開く…」で読み直してください。詳細は Guide.html の IGN 追加例を参照します。電圧はすべて仮想値です。

## 使い方

1. Windows x64 の配布版で Ecu.Simulator.exe を起動します。127.0.0.1 の UDP 36102 で待ち受けます。送信元は UDP 36101 に固定しています。
2. 「定義を開く」→「Excel を開く…」で Level.xlsx を選びます。模擬 CAN 入力だけでも状態遷移を確認できます。例として 90 を書いて Hold、0 を書いて Ready に戻ります。
3. 外部の通信相手が必要な場合は、別配布のゲートウェイの Start-Loopback.cmd を起動します。通信開始、読み書き、停止はホスト側から行います。ECU 側で通常応答・無応答・エラーを選択できます。

Service ID 1234、Version 1、ReadLevel 0001、SetLevel 0002、Heartbeat 0003 の専用サンプルです。実 CAN バスへの送信はありません。Excel の詳細は配布版 Guide.html または samples/StateMachine/Guide.html にあります。

## 開発

Visual Studio 2022 で EcuSimulator.sln を開き、Ecu.Simulator をスタートアップに指定します。ステートマシンの再利用には Ecu.StateMachine のみを参照します。

~~~powershell
dotnet build EcuSimulator.sln -c Release
dotnet test EcuSimulator.sln -c Release --no-build
dotnet run --project tests/Ecu.UiSmoke -c Release --no-build -- --layout out/Gui21
dotnet run --project tests/Ecu.UiSmoke -c Release
dotnet run --project src/Ecu.Simulator -c Release
./Publish.ps1
./Publish-StateMachine.ps1
~~~

自動接続試験では Ecu.Simulator.exe --headless --table Level.xlsx で画面なしでも起動できます。プロセス終了時に状態は失われます。















