// 待办存储纯逻辑检查：通过反射调用已构建的 DeskDrawer.dll 里的 TodoStore / TodoItem，不启动窗口、不依赖 WPF。
// 用法：dotnet run --file tools/todocheck.cs
#pragma warning disable IL2026, IL2072, IL2075, IL3050
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Text;

// file 应用的当前目录可能是仓库根，也可能是脚本所在目录：向上一路找 bin\Debug\net10.0-windows\DeskDrawer.dll
string? dll = null;
for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
{
    var candidate = Path.Combine(dir.FullName, "bin", "Debug", "net10.0-windows", "DeskDrawer.dll");
    if (File.Exists(candidate))
    {
        dll = candidate;
        break;
    }
}
if (dll == null)
{
    Console.WriteLine("FAIL  找不到已构建的 DeskDrawer.dll（先执行 dotnet build DeskDrawer.csproj -c Debug）");
    return 1;
}

var asm = Assembly.LoadFrom(dll);
var itemType = asm.GetType("DeskDrawer.Models.TodoItem")!;
var storeType = asm.GetType("DeskDrawer.Services.TodoStore")!;
var listType = typeof(ObservableCollection<>).MakeGenericType(itemType);
var list = (System.Collections.IList)Activator.CreateInstance(listType)!;
object NewStore(string dir) => Activator.CreateInstance(storeType, dir, list)!;

var textProp = itemType.GetProperty("Text")!;
var isDoneProp = itemType.GetProperty("IsDone")!;
var isHiddenProp = itemType.GetProperty("IsHidden")!;
var isEditingProp = itemType.GetProperty("IsEditing")!;
var editTextProp = itemType.GetProperty("EditText")!;
var storePathProp = storeType.GetProperty("Path")!;
var isDirtyProp = storeType.GetProperty("IsDirty")!;
var changedEvent = storeType.GetEvent("Changed")!;
var parseMethod = storeType.GetMethod("Parse")!;
var serializeMethod = storeType.GetMethod("Serialize")!;
var reloadMethod = storeType.GetMethod("ReloadIfChanged")!;
var saveNowMethod = storeType.GetMethod("SaveNow")!;
var addMethod = storeType.GetMethod("Add")!;
var removeMethod = storeType.GetMethod("Remove")!;
var moveMethod = storeType.GetMethod("Move")!;
var insertMethod = storeType.GetMethod("Insert")!;
var clearDoneMethod = storeType.GetMethod("ClearDone")!;
var wsFolderNameMethod = itemType.GetMethod("WorkspaceFolderName")!;
var wsNameProp = itemType.GetProperty("WorkspaceName")!;
var wsChangedEvent = itemType.GetEvent("PropertyChanged")!;

var fail = 0;
void Check(bool cond, string msg)
{
    if (cond) { Console.WriteLine("PASS  " + msg); }
    else { fail++; Console.WriteLine("FAIL  " + msg); }
}

string TextOf(object? item) => (string)textProp.GetValue(item)!;
bool DoneOf(object? item) => (bool)isDoneProp.GetValue(item)!;
bool Dirty(object store) => (bool)isDirtyProp.GetValue(store)!;
string PathOf(object store) => (string)storePathProp.GetValue(store)!;
object Add(object store, string text) => addMethod.Invoke(store, new object[] { text })!;
bool Remove(object store, object item) => (bool)removeMethod.Invoke(store, new object[] { item })!;
void MoveItem(object store, object item, int index) => moveMethod.Invoke(store, new object[] { item, index });
void InsertItem(object store, object item, int index) => insertMethod.Invoke(store, new object[] { item, index });
System.Collections.IList ClearDone(object store) => (System.Collections.IList)clearDoneMethod.Invoke(store, null)!;
bool Reload(object store) => (bool)reloadMethod.Invoke(store, null)!;
System.Collections.IList ParseItems(string text) => (System.Collections.IList)parseMethod.Invoke(null, new object[] { text })!;
string Serialize(object items) => (string)serializeMethod.Invoke(null, new object[] { items })!;
string OrderOf(System.Collections.IList items)
{
    var parts = new string[items.Count];
    for (var i = 0; i < items.Count; i++) { parts[i] = (string)textProp.GetValue(items[i])!; }
    return string.Join(",", parts);
}
string Escape(string text) => text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\uFEFF", "<BOM>");
string WsFolderName(string text) => (string)wsFolderNameMethod.Invoke(null, new object[] { text })!;
string WsNameOf(object item) => (string)wsNameProp.GetValue(item)!;

// 每个用例独立临时目录，全部结束后删除
var tempDirs = new List<string>();
string NewDir()
{
    var dir = Path.Combine(Path.GetTempPath(), "todocheck-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    tempDirs.Add(dir);
    return dir;
}

try
{
    // 1) 基础解析：小写 / 大写勾选
    var parsed = ParseItems("- [ ] 买牛奶\r\n- [x] 交报告\r\n- [X] 大写\r\n");
    Check(parsed.Count == 3 && OrderOf(parsed) == "买牛奶,交报告,大写", $"解析 3 条且文字按序：{parsed.Count} 条，[{OrderOf(parsed)}]");
    Check(!DoneOf(parsed[0]) && DoneOf(parsed[1]) && DoneOf(parsed[2]), $"勾选状态 false/true/true：{DoneOf(parsed[0])}/{DoneOf(parsed[1])}/{DoneOf(parsed[2])}");

    // 2) * 和 + 项目符号
    var parsed2 = ParseItems("* [ ] 星号\n+ [x] 加号");
    Check(parsed2.Count == 2 && OrderOf(parsed2) == "星号,加号", $"* / + 项目符号解析：{parsed2.Count} 条，[{OrderOf(parsed2)}]");
    Check(!DoneOf(parsed2[0]) && DoneOf(parsed2[1]), $"* / + 勾选状态 false/true：{DoneOf(parsed2[0])}/{DoneOf(parsed2[1])}");

    // 3) 空行跳过；不匹配行收编为未完成条目且去首尾空白
    var parsed3 = ParseItems("\r\n随便写的一行\n  - [x]  缩进  \n\n");
    Check(parsed3.Count == 2 && OrderOf(parsed3) == "随便写的一行,缩进", $"空行跳过、收编与去空白：{parsed3.Count} 条，[{OrderOf(parsed3)}]");
    Check(!DoneOf(parsed3[0]) && DoneOf(parsed3[1]), $"收编行未完成、任务行完成：{DoneOf(parsed3[0])}/{DoneOf(parsed3[1])}");

    // 4) CRLF / LF / BOM 三种写法
    var crlf = ParseItems("- [ ] 甲\r\n- [x] 乙\r\n");
    var lf = ParseItems("- [ ] 甲\n- [x] 乙\n");
    var bom = ParseItems("\uFEFF- [ ] 甲\r\n- [x] 乙\r\n");
    Check(crlf.Count == 2 && OrderOf(crlf) == "甲,乙", $"CRLF 解析：{crlf.Count} 条，[{OrderOf(crlf)}]");
    Check(lf.Count == 2 && OrderOf(lf) == "甲,乙", $"LF 解析：{lf.Count} 条，[{OrderOf(lf)}]");
    Check(bom.Count == 2 && OrderOf(bom) == "甲,乙", $"BOM 开头解析：{bom.Count} 条，[{OrderOf(bom)}]");

    // 5) 空文本
    Check(ParseItems("").Count == 0, $"空文本解析：{ParseItems("").Count} 条");
    Check(ParseItems("\r\n\r\n").Count == 0, $"全空行文本解析：{ParseItems("\r\n\r\n").Count} 条");

    // 6) 序列化往返与单行化
    var roundTrip = Serialize(ParseItems("- [ ] a\r\n- [x] b"));
    Check(roundTrip == "- [ ] a\r\n- [x] b", $"序列化往返：[{Escape(roundTrip)}]");
    var multiline = ParseItems("- [ ] 占位");
    textProp.SetValue(multiline[0], "第一行\n第二行");
    var singleLine = Serialize(multiline);
    Check(singleLine == "- [ ] 第一行 第二行", $"含换行的文字序列化成单行：[{Escape(singleLine)}]");

    // 7) 新目录建 store：空清单、不脏、无文件
    var dir7 = NewDir();
    var store7 = NewStore(dir7);
    Check(list.Count == 0, $"新目录建 store 条目数：{list.Count}");
    Check(!Dirty(store7), $"新目录建 store IsDirty：{Dirty(store7)}");
    Check(!File.Exists(PathOf(store7)), $"新目录建 store 文件不存在：存在={File.Exists(PathOf(store7))}");

    // 8) Add 三次 + SaveNow
    var dir8 = NewDir();
    var store8 = NewStore(dir8);
    var changed8 = 0;
    changedEvent.AddEventHandler(store8, new Action(() => changed8++));
    Add(store8, "一");
    Add(store8, "二");
    Add(store8, "三");
    Check(list.Count == 3, $"Add 三次后条目数：{list.Count}");
    Check(Dirty(store8), $"Add 后 IsDirty：{Dirty(store8)}");
    Check(changed8 == 3, $"Add 三次 Changed 触发次数：{changed8}");
    saveNowMethod.Invoke(store8, null);
    var text8 = File.ReadAllText(PathOf(store8));
    Check(File.Exists(PathOf(store8)) && text8 == Serialize(list), $"SaveNow 后文件全文与 Serialize 一致：[{Escape(text8)}]");
    Check(Directory.GetFiles(dir8, "*.tmp").Length == 0, $"SaveNow 后 .tmp 残留：{Directory.GetFiles(dir8, "*.tmp").Length} 个");
    Check(!Dirty(store8), $"SaveNow 后 IsDirty：{Dirty(store8)}");

    // 9) 不脏时 SaveNow 不写盘
    var dir9 = NewDir();
    var store9 = NewStore(dir9);
    Add(store9, "已保存");
    saveNowMethod.Invoke(store9, null);
    File.Delete(PathOf(store9));
    saveNowMethod.Invoke(store9, null);
    Check(!File.Exists(PathOf(store9)), $"不脏时 SaveNow 不重建文件：存在={File.Exists(PathOf(store9))}");

    // 10) 勾选置脏并落盘；视图属性不置脏
    var dir10 = NewDir();
    var store10 = NewStore(dir10);
    Add(store10, "勾选我");
    var changed10 = 0;
    changedEvent.AddEventHandler(store10, new Action(() => changed10++));
    isDoneProp.SetValue(list[0], true);
    Check(Dirty(store10) && changed10 == 1, $"条目勾选后置脏且 Changed +1：IsDirty={Dirty(store10)}，Changed={changed10}");
    saveNowMethod.Invoke(store10, null);
    var line10 = File.ReadAllLines(PathOf(store10))[0];
    Check(line10.StartsWith("- [x] ", StringComparison.Ordinal), $"落盘后对应行以 \"- [x] \" 开头：[{line10}]");
    isHiddenProp.SetValue(list[0], true);
    isEditingProp.SetValue(list[0], true);
    editTextProp.SetValue(list[0], "改文字");
    Check(!Dirty(store10), $"改 IsHidden / IsEditing / EditText 后 IsDirty：{Dirty(store10)}");

    // 11) SaveNow 后回声：ReloadIfChanged 为 false，条目实例不变
    var dir11 = NewDir();
    var store11 = NewStore(dir11);
    Add(store11, "回声");
    var first11 = list[0];
    saveNowMethod.Invoke(store11, null);
    var echoed = Reload(store11);
    Check(!echoed && ReferenceEquals(list[0], first11), $"SaveNow 后不重载：ReloadIfChanged={echoed}，同一实例={ReferenceEquals(list[0], first11)}");

    // 12) 外部追加一行 → 重载
    var dir12 = NewDir();
    var store12 = NewStore(dir12);
    Add(store12, "旧任务");
    saveNowMethod.Invoke(store12, null);
    File.AppendAllText(PathOf(store12), "\r\n- [ ] 新任务", new UTF8Encoding(false));
    var reloaded12 = Reload(store12);
    Check(reloaded12 && list.Count == 2, $"外部追加后重载：ReloadIfChanged={reloaded12}，条目数 {list.Count}");
    Check(TextOf(list[1]) == "新任务" && !DoneOf(list[1]), $"新条目文字与状态：[{TextOf(list[1])}]，IsDone={DoneOf(list[1])}");
    Check(!Dirty(store12), $"重载后 IsDirty：{Dirty(store12)}");

    // 13) 外部删除文件 → 重载为空
    var dir13 = NewDir();
    var store13 = NewStore(dir13);
    Add(store13, "将被删除");
    saveNowMethod.Invoke(store13, null);
    File.Delete(PathOf(store13));
    var reloaded13 = Reload(store13);
    Check(reloaded13 && list.Count == 0, $"外部删除文件后重载：ReloadIfChanged={reloaded13}，条目数 {list.Count}");

    // 14) Remove
    var dir14 = NewDir();
    var store14 = NewStore(dir14);
    var kept14 = Add(store14, "要移除的");
    var removed14 = Remove(store14, kept14);
    Check(removed14 && list.Count == 0, $"Remove 存在的条目：removed={removed14}，条目数 {list.Count}");
    var foreign14 = Activator.CreateInstance(itemType)!;
    var removedForeign14 = Remove(store14, foreign14);
    Check(!removedForeign14, $"Remove 不在列表的条目返回：{removedForeign14}");

    // 15) Move
    var dir15 = NewDir();
    var store15 = NewStore(dir15);
    var a15 = Add(store15, "a");
    Add(store15, "b");
    var c15 = Add(store15, "c");
    MoveItem(store15, c15, 0);
    Check(OrderOf(list) == "c,a,b", $"c 移到 0：[{OrderOf(list)}]");
    MoveItem(store15, a15, 2);
    Check(OrderOf(list) == "c,b,a", $"a 移到 2：[{OrderOf(list)}]");
    MoveItem(store15, a15, int.MaxValue);
    Check(OrderOf(list) == "c,b,a", $"newIndex 溢出夹到末尾（a 已在末尾）：[{OrderOf(list)}]");
    saveNowMethod.Invoke(store15, null);
    MoveItem(store15, a15, 2);
    Check(OrderOf(list) == "c,b,a" && !Dirty(store15), $"移到原位顺序不变且不置脏：[{OrderOf(list)}]，IsDirty={Dirty(store15)}");

    // 16) ClearDone
    var dir16 = NewDir();
    var store16 = NewStore(dir16);
    var done16a = Add(store16, "甲");
    Add(store16, "乙");
    var done16c = Add(store16, "丙");
    isDoneProp.SetValue(done16a, true);
    isDoneProp.SetValue(done16c, true);
    var done16 = ClearDone(store16);
    Check(done16.Count == 2 && OrderOf(done16) == "甲,丙", $"ClearDone 按原顺序返回已完成：{done16.Count} 条，[{OrderOf(done16)}]");
    Check(list.Count == 1 && OrderOf(list) == "乙", $"清除后剩余：{list.Count} 条，[{OrderOf(list)}]");
    saveNowMethod.Invoke(store16, null);
    var done16b = ClearDone(store16);
    Check(done16b.Count == 0 && !Dirty(store16), $"无已完成时返回空且不置脏：返回 {done16b.Count} 条，IsDirty={Dirty(store16)}");

    // 17) 空清单 + 文件不存在：SaveNow 不创建文件
    var dir17 = NewDir();
    var store17 = NewStore(dir17);
    saveNowMethod.Invoke(store17, null);
    Check(!File.Exists(PathOf(store17)), $"空清单且不脏 SaveNow 后文件不存在：存在={File.Exists(PathOf(store17))}");
    var tmp17 = Add(store17, "临时");
    Remove(store17, tmp17);
    saveNowMethod.Invoke(store17, null);
    Check(!File.Exists(PathOf(store17)) && !Dirty(store17), $"空清单（脏）SaveNow 后文件不存在：存在={File.Exists(PathOf(store17))}，IsDirty={Dirty(store17)}");

    // 18) 同一目录再建 store：从文件填充
    var dir18 = NewDir();
    var store18 = NewStore(dir18);
    Add(store18, "一");
    Add(store18, "二");
    saveNowMethod.Invoke(store18, null);
    NewStore(dir18);
    var text18 = File.ReadAllText(PathOf(store18));
    Check(list.Count == 2 && OrderOf(list) == "一,二" && text18 == Serialize(list), $"同目录重建 store 从文件填充：{list.Count} 条，[{OrderOf(list)}]，文件 [{Escape(text18)}]");

    // 19) Remove 后按原下标 Insert 回去
    var dir19 = NewDir();
    var store19 = NewStore(dir19);
    Add(store19, "甲");
    var item19 = Add(store19, "乙");
    isDoneProp.SetValue(item19, true);
    Remove(store19, item19);
    InsertItem(store19, item19, 1);
    Check(list.Count == 2 && list.IndexOf(item19) == 1, $"Insert 回原下标：条目数 {list.Count}，下标 {list.IndexOf(item19)}");
    Check(TextOf(item19) == "乙" && DoneOf(item19), $"Insert 保留文字与勾选：[{TextOf(item19)}]，IsDone={DoneOf(item19)}");
    Check(Dirty(store19), $"Insert 后 IsDirty：{Dirty(store19)}");

    // 20) 工作空间文件夹名：过滤 Windows 非法字符、去尾部点与空格，全非法时为空
    Check(WsFolderName("买菜清单") == "买菜清单", $"正常文字原样保留：[{WsFolderName("买菜清单")}]");
    var illegal20 = WsFolderName("a/b\\c:d*e?f\"g<h>i|j");
    Check(illegal20 == "abcdefghij", $"九个非法文件名字符全部剔除：[{illegal20}]");
    Check(WsFolderName("报告.") == "报告" && WsFolderName("草稿  ") == "草稿",
          $"尾部点与空格裁掉：[{WsFolderName("报告.")}] / [{WsFolderName("草稿  ")}]");
    Check(WsFolderName("???") == "", $"全非法字符过滤后为空：[{WsFolderName("???")}]");
    Check(WsFolderName(null!) == "", $"null 文本按空处理：[{WsFolderName(null!)}]");

    // 21) WorkspaceName 跟随文字并通知
    var wsItem = Activator.CreateInstance(itemType)!;
    textProp.SetValue(wsItem, "改名前");
    Check(WsNameOf(wsItem) == "改名前", $"WorkspaceName 取自文字：[{WsNameOf(wsItem)}]");
    var raisedWs = 0;
    wsChangedEvent.AddEventHandler(wsItem, new System.ComponentModel.PropertyChangedEventHandler((_, e) =>
    {
        if (e.PropertyName == "WorkspaceName")
        {
            raisedWs++;
        }
    }));
    textProp.SetValue(wsItem, "改<名>后");
    Check(raisedWs == 1 && WsNameOf(wsItem) == "改名后", $"改文字触发 WorkspaceName 通知且重算：{raisedWs} 次，[{WsNameOf(wsItem)}]");
}
finally
{
    foreach (var dir in tempDirs)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch
        {
            // 删不掉不判失败，留给系统临时目录清理
        }
    }
}

Console.WriteLine(fail == 0 ? "全部通过" : $"失败项: {fail}");
return fail == 0 ? 0 : 1;
