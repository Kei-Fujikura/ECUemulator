# 03　仕様書 ｜ 仮想通信と Excel 定義

## 起動・接続

Runtime/channels.json の port が待受ポート。既定は HTTP が `http://127.0.0.1:51000/api/v1`、WebSocket が `ws://127.0.0.1:51000/ws/v1`。同じ PC で使用する。JSON は UTF-8。HTTP 本文と WebSocket のテキストメッセージは上限 262144 バイト。バイナリの通信内容は JSON 内に HEX 文字列で格納する。

~~~text
Runtime\Ecu.Simulator.exe --virtual-only --table "Runtime\Products\Series\StarterSeries.xlsx" --part CAM-01
~~~

--virtual-only は SOME/IP の UDP 待受を使用しない。画面を出さない場合は --headless を加える。単品ファイルは --part 不要。品番は登録した文字列を指定。通信先は GET /channels の実際の一覧から選ぶ。Excel による製品読込時、UART のチャンネルは定義ブックに従う。

## HTTP 一覧

| メソッドとパス | 内容 |
|---|---|
| GET /channels、GET /status | 論理チャンネル、接続数と直近の要求 |
| GET /ecu、GET /machines | 代表状態、全マシンの状態と階層 |
| GET /variables、GET /timers、GET /actions | 変数、タイマーと直近の問題、アクションと配送状況 |
| GET /uart/examples | 現在の製品定義から組み立てた UART 要求例。数値例は 1 |
| GET /ports | 電圧ポートの現在値 |
| `PUT /ports/{name}` | 定義済みポートに `{"voltage":12.5}` などを入力 |
| POST /exchange | 通信要求を 1 件実行。Content-Type は application/json |
| POST /ecu/reset | 本文なし。共有モデルを初期状態へ戻す |

## 送受信形式

version は 1、requestId は 1～128 文字の空白だけではない識別子。要求ごとに一意にする。channel はチャンネル名。type が通信の種類。未定義プロパティは送らない。

| type | 入力 | 応答 |
|---|---|---|
| uart.tx | data にヘッダーから終端までを含む HEX | frames の uart.rx。data が null の場合は無応答 |
| can.tx | id に 0x 付き標準 ID、data にデータ、fd はチャンネルと一致 | can.rx の id と data。該当なしでは空配列になり得る |
| someip.raw | data に SOME/IP ヘッダーを含む完全な電文 | someip.raw.rx の data |
| someip.request | serviceId、instanceId、methodId は 0x 付き、payload は本文 HEX | someip.response の returnCode と payload |
| uart.subscribe / uart.unsubscribe | WebSocket のみ。対象 UART を指定 | subscribed と以後の uart.notify |
| can.subscribe / can.unsubscribe | WebSocket のみ。対象 CAN を指定 | subscribed と以後の can.notify |

通常の送信応答は version、requestId、channel、pending、frames を返す。frames は 0 件以上。HTTP で UART が pending の場合は次の POST へ継ぎ足せない。分割受信には WebSocket を使用する。通知は source と sequence を持ち、要求への返信と区別する。接続の送信キューは 128 件で、通知を追加できない場合はその接続を終了する。再接続時には購読し直す。

### 仮想 CAN の練習

ホスト送信を停止し、SharedSeries.xlsx の CAM-01 を選択。次の内容を POST /exchange する。応答は can.rx、ID 0x460、data D001。これは模擬電源をオンにする例。使用後は data を C000 にして送る。

~~~json
{"version":1,"requestId":"power-on","channel":"CAN1","type":"can.tx","id":"0x360","data":"C001","fd":false,"extended":false}
~~~

標準 ID は 0x000～0x7FF。Classical CAN は最大 8 バイト。CAN FD は仮想入力の長さ上限 64 バイトで、Excel の CAN通信 による応答は Classical CAN 向け。実バスの仲裁、物理層、厳密な周期精度は再現しない。SOME/IP の簡易サンプルは Service 0x1234、Instance 0x0001、Method 1 読出し・2 書込み・3 ハートビート。汎用サービス定義の全機能は扱わない。

## Excel の入力契約

見出しは 6 行目、データは 7 行目から。シート名と必須列の順を維持し、実行セルに数式を入れない。状態遷移の B4 と D4 は基本の初期状態と値。次状態が空なら現在状態を維持、値の更新が空なら Keep。出力の Reply / Reject / Silent は必須。

| シート | 参照と制約 |
|---|---|
| 品番一覧、動作一覧 | 品番は一意。標準は残す。先頭ゼロのある品番は文字列で入力 |
| 設定項目、動作差分 | 動作と項目の組は一意。空欄は共通値、0 は固定値。標準に差分は指定しない |
| 内部変数、アクション | 型、初期値、範囲、RAM / ROM を指定。アクションは Require、Set、Add、Emit |
| UART設定、UART通信 | チャンネル、文字コード、ヘッダー、終端、長さ。要求と応答は text:、hex:、対応する struct: 形式 |
| CAN通信、CAN自発送信 | 要求の ID・データ・イベントと応答、通知の送信条件 |
| タイマー、自発送信 | 10～86400000 ms。OneShot / Periodic。通知は状態とイベントに対応付ける |
| ホスト通信 | 実行名、チャンネル、イベント、入力値、Text / Hex、待ち時間 ms。ホストが使う |

入力エラーは HTTP 400 や WebSocket の error で通知される。接続先 Host や Origin の不一致は 403。通信が成功しても要求が拒否される場合がある。シートとセル番地、フレームの detail、現在の状態を順に調べる。

## .NET Framework 4.8.1 の検査ホストに接続する

Host481/UartHost481.sln を VS2022 で開き、4.8.1 のターゲットパックを用意して Release ビルドする。初回サンプルの CAM-01 を本体で「単品 Excel に保存」し、展開フォルダー直下に Product.xlsx として置く。同じフォルダーを起点に次の順で実行する。

~~~powershell
.\Host481\bin\Release\UartHost481.exe --excel .\Product.xlsx
.\Host481\bin\Release\UartHost481.exe --excel .\Product.xlsx SetLevel
.\Host481\bin\Release\UartHost481.exe --excel .\Product.xlsx GetLevel
~~~

1 行目は実行名と電文の一覧。続く 2 行で OK 42、LEVEL=42 を確認する。ExcelRequest.cs が定義を読み、VirtualUartClient481.cs が送受信する。ホスト側で製品専用の送受信コードを生成する必要はない。.NET 8 のクライアント実装は UartHost に収録。
