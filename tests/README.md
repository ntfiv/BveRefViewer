# テスト

`BveRefViewer.Tests` は、BveRefViewer のコア（画面を持たない部分）のテストです。

本体は .NET Framework 4.8 の WinForms アプリのため、テストプロジェクトは .NET 8 で、
コアのソースファイルをリンクして取り込む形にしています（コピーではないので、本体を直せばテスト対象も変わります）。

実行:

```
dotnet test
```

Visual Studio のテスト エクスプローラーでもそのまま実行できます。

対象: 文字コード判定（BveText）、PE 情報（PeInfo）、プラグイン設定ファイルの選択（RefScanner.SelectConfigFiles）、
参照たどり（RefScanner）、気動車車両パックの同梱データ（DcPackData）、入っているパックの版の見分け（DcPackInstall）、
概要の気動車パック欄の組み立て（DataSummary）、最新版への直し方（DcFixGuide。ファイルを書き換えないこと）、
マップの文と式の読み方（複数行の文・`+` でつないだ式・乱数で決まるファイル名）、公開用にまとめる（Publisher。含めるもの・外部・コピー）。
1行ずつ読む読み込み（BveText.OpenLines）が全体を読む読み込みと同じ結果になること（文字コード・改行・1MB を超えるファイル・キャンセル）、
.x のテクスチャ（行をまたぐ書き方・64MB を超えるファイル）。
フォルダの列挙（FileWalker。以前と同じ並び・大きさ・キャンセル・輪になるジャンクション）、MatchPattern の打ち切り、
調べる間のキャッシュ（ScanSession。使い回しても同じツリー・行番号になること、変わったファイルは読み直すこと）、
配下の問題の数（RefNode.CountProblems。ノードごとに数えた値と同じ・深いツリー）。
ファイルを作って確かめるテストの一部は Windows でだけ動きます（それ以外ではすぐ終わります）。
