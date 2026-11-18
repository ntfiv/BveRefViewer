# DcPackData(気動車車両パックの版の情報を作る)

BveRefViewer に同梱する `src\BveRefViewer\DcTrainPack.dat` を作る道具です。BveRefViewer の利用者は使う必要はありません。
気動車車両パック [BveDcTrainPack](https://github.com/mikangogo/BveDcTrainPack) に新しい版が出たら、これでデータを作り直して
BveRefViewer をビルドし直すと、新しい版まで判定できるようになります。

## 使い方

.NET 8 以降の SDK と Git が要ります。

```
git clone https://github.com/mikangogo/BveDcTrainPack.git <クローン先>
cd tools\DcPackData
dotnet run -c Release -- <クローン先> ..\..\src\BveRefViewer\DcTrainPack.dat
```

2回目からは、クローン先で `git pull` してから同じように実行します。

## 書き出すもの

全コミットについて、各版にあったファイル、`Plugin`・`Plugin64` の DLL の中身(git の blob id)、
`AutomaticBrakeSystem.dll` が知っている方式の名前と必須の項目、方式ごとの古いブレーキ DLL が知っている項目名を書き出します。
必須かどうかは DLL の設定クラスのメタデータから読みます(DLL は実行しません)。形式は [Program.cs](Program.cs) の先頭に書いてあります。

名前が変わっただけのファイル(応急修復で書き換えるもの)と、消えたファイルの移行先の案内は、Program.cs の `renames`・`moves` に手で書きます。
新しい版でファイルの名前が変わったら、ここに足してください。
