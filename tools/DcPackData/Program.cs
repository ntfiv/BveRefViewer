// DcPackData: 気動車車両パック BveDcTrainPack(https://github.com/mikangogo/BveDcTrainPack )の全コミットを読み、
// BveRefViewer が同梱する「版の情報」(DcTrainPack.dat)を書き出す。
//
// 使い方: dotnet run -- <BveDcTrainPack を git clone したフォルダ> <出力する DcTrainPack.dat>
//
// 書き出すもの(1行1件、タブ区切り。版はコミットの番号(古い順に 0 から)の範囲「0-12,15-107」で書く)
//   C  短いハッシュ  日付  説明              コミット(古い順)
//   F  範囲  パス                            その版にあるファイル(パックのフォルダからの相対パス。/ 区切り)
//   H  範囲  パス  blob id                   Plugin・Plugin64 の DLL の中身(今入っているパックの版を見分けるのに使う)
//   S  範囲  名前,…                          AutomaticBrakeSystem.dll が知っている SystemType
//   B  範囲  名前,…                          AutomaticBrakeSystem.dll が知っている CombinedFormationType
//   Q  範囲  SystemType  項目,…              その SystemType で必須の項目(書かないと読み込みで止まる)
//   N  範囲  SystemType  項目,…              その SystemType の音の設定(SoundFilesRootPath の Sound.txt の [AutomaticBrake])で必須の項目
//   Z  範囲  弁の設定クラス  項目,…          弁ごとの設定(BrksSettings…)で必須の項目。どの方式がどの弁を使うかは
//                                            DLL から分からないので、直し方ではパック同梱の同じ方式の設定に書かれているものだけを使う
//   D  DLL名  範囲                           方式ごとの古いブレーキ DLL(C26.dll など)がある版
//   W  DLL名  範囲  項目名                   その DLL が知っている設定の項目名(全部の版が知っている項目は省く)。
//                                            古い DLL は必須の項目を読み出せないので、項目名の世代の違いで合う版を推定するのに使う
//   R  古いパス  新しいパス  説明            名前が変わったファイル(直し方で書き換える行を示す。下の Renames に手で書く)
//   M  古いパス  説明                         消えたファイルの移行先の案内(自動では直さない。下の Moves に手で書く)
//
// 必須かどうかは、その版の AutomaticBrakeSystem.dll の設定クラス(VclsSettings…)のプロパティに
// UseDefaultOnLost 属性が付いているかで決める(DLL は実行せず、メタデータだけを読む)。
// 音の設定は、音のクラス(VclsSoundEffects…)の型が AtsAudioTrack のプロパティをすべて必須とする。
// 方式と音のクラスは名前で対応させ(VclsSoundEffectsC26 = C26)、無ければ共通のクラス(VclsSoundEffects_DcCommon)とみなす。

using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

if (args.Length < 2)
{
    Console.WriteLine("使い方: DcPackData <BveDcTrainPack のクローン> <出力する DcTrainPack.dat>");
    return 2;
}
var git = new Git(args[0]);

// 名前が変わっただけのファイル(中身の構成が同じで、パスを書き換えれば読み込める)
var renames = new (string from, string to, string note)[]
{
    ("Notch/Dmf15Hsa_Dw10_2995_810/", "Notch/Dmf15Hsa_Dw10_2995_820/",
     "2025-01-30 にフォルダー名が変わった(車輪径 810mm → 820mm の曲線。性能が少し変わる)"),
};
// 消えたファイルの案内(移行先が車両ごとに違うので、自動では直さない)
var moves = new (string from, string note)[]
{
    ("Notch/Dmf13Hs_Tc2a_2613_860/", "2025-01-30 に廃止。キハ185 系は Notch/Kiha185_2Mm、ほかは Notch/Dmf13Hs_Tc2a_2976_820(Notch_Engine1.txt・Notch_Engine2.txt)に移った"),
    ("Plugin/AirBrake/CLE/", "方式ごとのブレーキ DLL は 2024-09-07〜11-22 に廃止。Plugin/AirBrake/AutomaticBrakeSystem.dll と [AutomaticBrakeSystem.dll] の SystemType・CombinedFormationType に書き換える"),
    ("Plugin/AirBrake/DA/", "2024-09-07 に廃止。Plugin/AirBrake/AutomaticBrakeSystem.dll と SystemType = DA に書き換える"),
    ("Plugin/AirBrake/DAE/", "2024-09-07 に廃止。Plugin/AirBrake/AutomaticBrakeSystem.dll と SystemType = DAE に書き換える"),
    ("Plugin/AirBrake/DARE/", "2024-09-07 に廃止。Plugin/AirBrake/AutomaticBrakeSystem.dll と SystemType = C2J に書き換える"),
    ("Plugin/AirBrake/DARS/", "2024-09-07 に廃止。SystemType = C3 も 2024-09-30 に廃止されたので、CombinedFormationType = jr_dc80 に書き換える"),
    ("Plugin/AirBrake/DE/", "2024-09-07 に廃止。Plugin/AirBrake/AutomaticBrakeSystem.dll と SystemType = DE に書き換える"),
};

var commits = git.Text("log", "--reverse", "--date=short", "--format=%H%x09%h%x09%ad%x09%s")
    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
    .Select(l => l.TrimEnd('\r').Split('\t', 4))
    .Select(p => (full: p[0], shortId: p[1], date: p[2], subject: p.Length > 3 ? p[3] : ""))
    .ToList();
Console.WriteLine($"コミット: {commits.Count}");

// パス(大文字小文字を区別しない) → その版にあるか。表示用に最後に見た綴りを残す
var files = new Dictionary<string, (string name, bool[] at)>(StringComparer.OrdinalIgnoreCase);
var dlls = new Dictionary<(string path, string oid), bool[]>();
var absInfo = new List<DllInfo>();          // コミットごとの AutomaticBrakeSystem.dll(無ければ null)
var absCache = new Dictionary<string, DllInfo>();
// 方式ごとの古いブレーキ DLL(ファイル名) → ある版、項目名ごとの知っている版
var oldDlls = new Dictionary<string, (bool[] at, Dictionary<string, bool[]> words)>(StringComparer.OrdinalIgnoreCase);
var vocabCache = new Dictionary<string, HashSet<string>>();
for (int i = 0; i < commits.Count; i++)
{
    DllInfo abs = null;
    foreach (var e in Encoding.UTF8.GetString(git.Bytes("ls-tree", "-r", "-z", commits[i].full)).Split('\0', StringSplitOptions.RemoveEmptyEntries))
    {
        int tab = e.IndexOf('\t');
        var meta = e[..tab].Split(' ');
        var path = e[(tab + 1)..];
        if (!files.TryGetValue(path, out var f)) f = (path, new bool[commits.Count]);
        f.at[i] = true;
        files[path] = (path, f.at);
        var lower = path.ToLowerInvariant();
        if (lower.EndsWith(".dll") && (lower.StartsWith("plugin/") || lower.StartsWith("plugin64/")))
        {
            var key = (lower, meta[2]);
            if (!dlls.TryGetValue(key, out var at)) dlls[key] = at = new bool[commits.Count];
            at[i] = true;
        }
        if (lower == "plugin/airbrake/automaticbrakesystem.dll")
        {
            if (!absCache.TryGetValue(meta[2], out abs)) absCache[meta[2]] = abs = DllInfo.Analyze(git.Bytes("cat-file", "blob", meta[2]));
        }
        else if (lower.StartsWith("plugin/airbrake/") && lower.EndsWith(".dll"))
        {
            // 方式ごとの古いブレーキ DLL: 版ごとに知っている項目名を集める
            string dll = Path.GetFileName(lower);
            if (!vocabCache.TryGetValue(meta[2], out var vocab)) vocabCache[meta[2]] = vocab = Vocabulary(git.Bytes("cat-file", "blob", meta[2]));
            if (!oldDlls.TryGetValue(dll, out var od)) oldDlls[dll] = od = (new bool[commits.Count], new Dictionary<string, bool[]>(StringComparer.OrdinalIgnoreCase));
            od.at[i] = true;
            foreach (var w in vocab)
            {
                if (!od.words.TryGetValue(w, out var wa)) od.words[w] = wa = new bool[commits.Count];
                wa[i] = true;
            }
        }
    }
    absInfo.Add(abs);
}

var sb = new StringBuilder();
sb.AppendLine("# BveDcTrainPack の版の情報。tools\\DcPackData で生成する(手で直さない)");
sb.AppendLine($"# 生成元: https://github.com/mikangogo/BveDcTrainPack  最新: {commits[^1].shortId} {commits[^1].date}");
foreach (var c in commits) sb.AppendLine($"C\t{c.shortId}\t{c.date}\t{c.subject.Replace('\t', ' ')}");
foreach (var (name, at) in files.Values.OrderBy(v => v.name, StringComparer.OrdinalIgnoreCase))
    sb.AppendLine($"F\t{Ranges(at)}\t{name}");
foreach (var ((path, oid), at) in dlls.OrderBy(d => d.Key.path).ThenBy(d => Array.IndexOf(d.Value, true)))
    sb.AppendLine($"H\t{Ranges(at)}\t{path}\t{oid}");

// AutomaticBrakeSystem.dll: 中身が同じ版をまとめて書く
foreach (var g in absInfo.Select((a, i) => (a, i)).Where(x => x.a != null).GroupBy(x => x.a))
{
    var at = new bool[commits.Count];
    foreach (var x in g) at[x.i] = true;
    var info = g.Key;
    string r = Ranges(at);
    sb.AppendLine($"S\t{r}\t{string.Join(",", info.Systems.OrderBy(x => x))}");
    sb.AppendLine($"B\t{r}\t{string.Join(",", info.Formations.OrderBy(x => x))}");
    foreach (var (system, keys) in info.Required.OrderBy(k => k.Key))
        sb.AppendLine($"Q\t{r}\t{system}\t{string.Join(",", keys)}");
    foreach (var (cls, keys) in info.ValveRequired.OrderBy(k => k.Key))
        sb.AppendLine($"Z\t{r}\t{cls}\t{string.Join(",", keys)}");
    foreach (var system in info.Systems.OrderBy(x => x))
    {
        var keys = info.SoundRequiredFor(system);
        if (keys != null) sb.AppendLine($"N\t{r}\t{system}\t{string.Join(",", keys)}");
    }
}
foreach (var (dll, (at, words)) in oldDlls.OrderBy(d => d.Key))
{
    sb.AppendLine($"D\t{dll}\t{Ranges(at)}");
    foreach (var (w, wa) in words.OrderBy(x => x.Key, StringComparer.Ordinal))
    {
        // その DLL のある版すべてが知っている項目名は、版を見分けるのに役立たないので省く
        bool everywhere = true;
        for (int i = 0; i < at.Length; i++) if (at[i] && !wa[i]) { everywhere = false; break; }
        if (!everywhere) sb.AppendLine($"W\t{dll}\t{Ranges(wa)}\t{w}");
    }
}
foreach (var (from, to, note) in renames) sb.AppendLine($"R\t{from}\t{to}\t{note}");
foreach (var (from, note) in moves) sb.AppendLine($"M\t{from}\t{note}");

File.WriteAllText(args[1], sb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"書き出し: {args[1]}(ファイル {files.Count}・DLL {dlls.Count}・ブレーキ DLL {absCache.Count} 種類)");
return 0;

// DLL が知っている項目名: 文字列の定数(設定を名前で読む版)とプロパティ名(設定クラスで読む版)のうち、識別子の形のもの
static HashSet<string> Vocabulary(byte[] bytes)
{
    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    using var pe = new PEReader(new MemoryStream(bytes));
    var md = pe.GetMetadataReader();
    int size = md.GetHeapSize(HeapIndex.UserString);
    for (var h = MetadataTokens.UserStringHandle(1); !h.IsNil && MetadataTokens.GetHeapOffset(h) < size; h = md.GetNextHandle(h))
    {
        var s = md.GetUserString(h);
        if (Regex.IsMatch(s, "^[A-Za-z][A-Za-z0-9]{3,}$")) set.Add(s);
    }
    foreach (var ph in md.PropertyDefinitions)
    {
        var s = md.GetString(md.GetPropertyDefinition(ph).Name);
        if (Regex.IsMatch(s, "^[A-Za-z][A-Za-z0-9]{3,}$")) set.Add(s);
    }
    return set;
}

// 例: 「0-12,15-107」
static string Ranges(bool[] at)
{
    var parts = new List<string>();
    for (int i = 0; i < at.Length; i++)
    {
        if (!at[i]) continue;
        int j = i;
        while (j + 1 < at.Length && at[j + 1]) j++;
        parts.Add(i == j ? $"{i}" : $"{i}-{j}");
        i = j;
    }
    return string.Join(",", parts);
}

class Git(string repo)
{
    public byte[] Bytes(params string[] a)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(repo);
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=false");
        foreach (var x in a) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi);
        var err = p.StandardError.ReadToEndAsync();
        using var ms = new MemoryStream();
        p.StandardOutput.BaseStream.CopyTo(ms);
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"git {string.Join(' ', a)} が失敗: {err.Result}");
        return ms.ToArray();
    }
    public string Text(params string[] a) => Encoding.UTF8.GetString(Bytes(a));
}

/// <summary>AutomaticBrakeSystem.dll のメタデータから読んだ、方式の名前と必須の項目。</summary>
class DllInfo
{
    public HashSet<string> Systems = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Formations = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>SystemType(小文字) → 必須の項目。</summary>
    public Dictionary<string, List<string>> Required = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>弁の設定クラス(BrksSettings…) → 必須の項目。</summary>
    public Dictionary<string, List<string>> ValveRequired = new(StringComparer.Ordinal);
    /// <summary>音のクラス(VclsSoundEffects の後ろ。例: C26、_DcCommon) → 必須の項目。</summary>
    public Dictionary<string, List<string>> SoundRequired = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>その方式の音の必須の項目(音のクラスが無い版はnull)。</summary>
    public List<string> SoundRequiredFor(string system)
        => SoundRequired.TryGetValue(system, out var k) ? k : SoundRequired.TryGetValue("_DcCommon", out var c) ? c : null;

    public static DllInfo Analyze(byte[] bytes)
    {
        var info = new DllInfo();
        using var pe = new PEReader(new MemoryStream(bytes));
        var md = pe.GetMetadataReader();
        int size = md.GetHeapSize(HeapIndex.UserString);
        for (var h = MetadataTokens.UserStringHandle(1); !h.IsNil && MetadataTokens.GetHeapOffset(h) < size; h = md.GetNextHandle(h))
        {
            var s = md.GetUserString(h);
            // SystemType の名前(DLL の中では小文字: c26, c2j, c3, da, dae, de, der)と、編成の名前(jr_dc80 など)
            if (Regex.IsMatch(s, "^(c[0-9]+[a-z0-9]*|da[a-z]?|de[a-z]?|smee)$")) info.Systems.Add(s);
            if (Regex.IsMatch(s, "^jr_[a-z0-9_]+$")) info.Formations.Add(s);
        }
        string TypeName(EntityHandle h) => h.Kind switch
        {
            HandleKind.TypeReference => md.GetString(md.GetTypeReference((TypeReferenceHandle)h).Name),
            HandleKind.TypeDefinition => md.GetString(md.GetTypeDefinition((TypeDefinitionHandle)h).Name),
            _ => "",
        };
        string AttrName(CustomAttributeHandle ah)
        {
            var a = md.GetCustomAttribute(ah);
            return a.Constructor.Kind switch
            {
                HandleKind.MemberReference => TypeName(md.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent),
                HandleKind.MethodDefinition => md.GetString(md.GetTypeDefinition(md.GetMethodDefinition((MethodDefinitionHandle)a.Constructor).GetDeclaringType()).Name),
                _ => "",
            };
        }
        foreach (var th in md.TypeDefinitions)
        {
            var t = md.GetTypeDefinition(th);
            var name = md.GetString(t.Name);
            if (name.StartsWith("VclsSoundEffects"))
            {
                // 音のクラス: 型が AtsAudioTrack のプロパティはすべて必須(Default… 属性は音量などの既定値で、省略できる印ではない。
                // 実機で Controller_0To1 が無いと止まることを確認)。AtsMotorNoise(ShoeNoise)は別のファイルから読むので除く。
                // 基底の AtsBehaviour… の項目も除く
                var keys = new List<string>();
                for (var cur = t; ;)
                {
                    foreach (var ph in cur.GetProperties())
                    {
                        var p = md.GetPropertyDefinition(ph);
                        var attrs = p.GetCustomAttributes().Select(AttrName).ToList();
                        var pname = md.GetString(p.Name);
                        var type = p.DecodeSignature(new TypeNames(md), null).ReturnType;
                        if (type != "AtsAudioTrack" || attrs.Contains("Skip") || keys.Contains(pname)) continue;
                        keys.Add(pname);
                    }
                    if (cur.BaseType.Kind != HandleKind.TypeDefinition) break;
                    cur = md.GetTypeDefinition((TypeDefinitionHandle)cur.BaseType);
                    if (md.GetString(cur.Name).StartsWith("AtsBehaviour")) break;
                }
                if (keys.Count > 0) info.SoundRequired[name["VclsSoundEffects".Length..]] = keys;
                continue;
            }
            bool valve = name.StartsWith("BrksSettings");
            if (!name.StartsWith("VclsSettings") && !valve) continue;
            var required = new List<string>();
            var seen = new HashSet<string>();
            for (var cur = t; ;)
            {
                foreach (var ph in cur.GetProperties())
                {
                    var p = md.GetPropertyDefinition(ph);
                    var attrs = p.GetCustomAttributes().Select(AttrName).ToList();
                    var pname = md.GetString(p.Name);
                    if (attrs.Contains("Skip") || attrs.Contains("MccbName") || !seen.Add(pname)) continue;
                    if (!attrs.Contains("UseDefaultOnLost")) required.Add(pname);
                }
                if (cur.BaseType.Kind != HandleKind.TypeDefinition) break;
                cur = md.GetTypeDefinition((TypeDefinitionHandle)cur.BaseType);
            }
            if (valve)
            {
                if (required.Count > 0) info.ValveRequired[name] = required;
                continue;
            }
            var system = name["VclsSettings".Length..].ToLowerInvariant();
            if (system.Length > 0 && required.Count > 0) info.Required[system] = required;
        }
        return info;
    }
}

/// <summary>プロパティの型の名前を読む(型を比べるだけなので、ジェネリックなどは大まかな名前で返す)。</summary>
class TypeNames(MetadataReader md) : ISignatureTypeProvider<string, object>
{
    public string GetPrimitiveType(PrimitiveTypeCode c) => c.ToString();
    public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => md.GetString(md.GetTypeDefinition(h).Name);
    public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => md.GetString(md.GetTypeReference(h).Name);
    public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) => "?";
    public string GetSZArrayType(string e) => e + "[]";
    public string GetArrayType(string e, ArrayShape s) => e + "[,]";
    public string GetByReferenceType(string e) => e + "&";
    public string GetPointerType(string e) => e + "*";
    public string GetGenericInstantiation(string g, System.Collections.Immutable.ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
    public string GetGenericTypeParameter(object c, int i) => "T" + i;
    public string GetGenericMethodParameter(object c, int i) => "M" + i;
    public string GetFunctionPointerType(MethodSignature<string> s) => "fn";
    public string GetModifiedType(string m, string u, bool r) => u;
    public string GetPinnedType(string e) => e;
}
