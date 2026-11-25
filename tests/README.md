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
ファイルを作って確かめるテストの一部は Windows でだけ動きます（それ以外ではすぐ終わります）。
