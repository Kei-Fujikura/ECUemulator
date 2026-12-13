# 01　入門書 ｜ 仮想 UART で値を書いて読み返す

**ゴール**　模擬製品の明るさを 10 から 42 に変更し、再読出しと初期化を確認する。Windows x64 用 Handbook ZIP には実行ファイル、Excel 定義、試行用クライアントを収録。最初の通信では Excel 本体、実 COM ポート、CAN 機器、別のゲートウェイは不要。

## 初回の手順

1. ZIP を展開する。既に開いているシミュレーターを閉じ、検査ホストの自動送信を止める。練習で値を変更し、最後に ECU 全体を初期化する。
2. **01-Start.cmd** を開く。本体に CAM-01、Active、Level 10 が表示されることを確認する。起動対象は Runtime/Products/Series/StarterSeries.xlsx。仮想通信の待受は 127.0.0.1 の 51000。
3. 本体で「UART モニター」を開く。**02-Try.cmd** を実行し、次の 3 組が順に表示されることを確認する。最後の値は 10 に戻る。途中の値を見たい場合は次の Postman 手順を使う。
4. 使い終えたらシミュレーターのウィンドウを閉じる。

| 送信 | 応答 | 確認できること |
|---|---|---|
| SET=42 | OK 42 | 変数 Level に 42 を記録 |
| GET? | LEVEL=42 | 別の要求でも値を保持 |
| 初期化後の GET? | LEVEL=10 | 定義の初期値に戻った |

## Postman で 1 件ずつ試す

FirstRun.postman_collection.json を取り込み、上から順に Send する。03 の後で本体の Level を見る。05 では変数一覧、06 では初期化、07 では初期値の読出しを確認できる。PowerShell を実行できない環境ではこの手順だけでよい。

~~~http
POST http://127.0.0.1:51000/api/v1/exchange
Content-Type: application/json

{"version":1,"requestId":"set-42","channel":"UART1","type":"uart.tx","data":"5345543D34320D0A"}
~~~

UART1 の文字コードは UTF-8。この要求は ASCII 範囲の文字で、53 45 54 が SET、3D が等号、34 32 が 42、0D 0A が終端の CR LF。受信した frames の先頭の data が 4F4B2034320D0A なら OK 42 と CR LF である。

## Excel で追う 1 本の要求

StarterSeries.xlsx のコピーを開き、下の順で 7 行目を確認する。元のサンプルは残す。

| シート | 注目する値 | 意味 |
|---|---|---|
| ホスト通信 | SetLevel、42、Text、2000 | Excel 対応ホストが使う入力値、受信形式、待ち時間 |
| UART設定 | UART1、UTF-8、0D 0A | 本文と終端の区切り |
| UART通信 | `text:SET={value}`、SetLevel、Level、Input | 数値を取り出し、イベントに対応付ける |
| 状態遷移 | Active、SetLevel、0～100、Reply | 受け付ける状態と範囲 |
| 内部変数 | Level、UInt8、初期値 10、RAM | 可変の値を保持する |

**変更練習**　コピーの「内部変数」C7 を 15 に変えて保存する。本体の「品番・動作…」→「シリーズを開く」からコピーを選び、CAM-01 を初期化する。Postman の 04 だけを送ると LEVEL=15。02-Try.cmd は元の初期値 10 を確認するため、変更練習後は 01-Start.cmd で元のサンプルを起動し直す。Client.ps1 の送信値は固定で、ホスト通信シートを変更しても変化しない。

## 応答がない場合

- 接続できない場合は本体の仮想通信表示と 51000 の重複を確認。複数のシミュレーターを同じ待受で使わない。
- pending が true なら終端や長さを確認する。HTTP では同じ要求内で 1 フレームを完結させる。
- ERR は仮想製品が返した拒否。Active、値の範囲、読み込んだ品番を確認する。
- 別の製品に切り替える前にホストの送信を止める。Excel は保存して閉じてから再読込する。

## ソースから実行する場合

VS2022 と .NET 8 SDK を使用。EcuSimulator 直下で次を実行すると単品版で同じ基本通信を試せる。品番表示はない。別端末で samples/FirstRun/Client.ps1 を実行する。

~~~powershell
dotnet run --project src/Ecu.Simulator -c Release -- --virtual-only --table "$PWD\samples\Products\Starter\Starter.xlsx"
~~~
