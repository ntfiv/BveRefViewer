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
参照たどり（RefScanner）、気動車車両パックの同梱データ（DcPackData）、応急修復の書き換え（DcRepairPlan）。

既知の問題として Skip しているテストが1件あります（応急修復 Apply の部分適用）。
直したら Skip を外してください。
