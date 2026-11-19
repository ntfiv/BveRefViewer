# DcPackData(気動車車両パックの版の情報を作る)

BveRefViewer に同梱する `src\BveRefViewer\DcTrainPack.dat` を作る道具です(開発用。利用者は使いません)。
[BveDcTrainPack](https://github.com/mikangogo/BveDcTrainPack) に新しい版が出たら、データを作り直して BveRefViewer をビルドし直します。

## 使い方

.NET 8 以降の SDK と Git が要ります。

```
git clone https://github.com/mikangogo/BveDcTrainPack.git <クローン先>
cd tools\DcPackData
dotnet run -c Release -- <クローン先> ..\..\src\BveRefViewer\DcTrainPack.dat
```

2回目からは、クローン先で `git pull` してから実行します。

データの形式は [Program.cs](Program.cs) の先頭にあります。名前が変わったファイルと消えたファイルの案内は、
Program.cs の `renames`・`moves` に手で書きます。
