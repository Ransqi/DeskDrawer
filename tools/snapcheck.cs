// 纯几何检查：通过反射调用已构建的 DeskDrawer.dll 里的 SnapEngine.Move / Resize，不启动任何窗口。
// 用法：dotnet run --file tools/snapcheck.cs
#pragma warning disable IL2026, IL2072, IL2075, IL3050
using System;
using System.IO;
using System.Reflection;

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
var rectType = asm.GetType("DeskDrawer.Services.Native+RECT")!;
var guideType = asm.GetType("DeskDrawer.Services.SnapGuide")!;
var resultType = asm.GetType("DeskDrawer.Services.SnapResult")!;
var engineType = asm.GetType("DeskDrawer.Services.SnapEngine")!;
var moveMethod = engineType.GetMethod("Move", BindingFlags.Public | BindingFlags.Static)!;
var resizeMethod = engineType.GetMethod("Resize", BindingFlags.Public | BindingFlags.Static)!;
var rectProp = resultType.GetProperty("Rect")!;
var verticalProp = resultType.GetProperty("Vertical")!;
var horizontalProp = resultType.GetProperty("Horizontal")!;
var posProp = guideType.GetProperty("Pos")!;
var fromProp = guideType.GetProperty("From")!;
var toProp = guideType.GetProperty("To")!;

object R(int left, int top, int right, int bottom)
{
    var rect = Activator.CreateInstance(rectType)!;
    rectType.GetField("Left")!.SetValue(rect, left);
    rectType.GetField("Top")!.SetValue(rect, top);
    rectType.GetField("Right")!.SetValue(rect, right);
    rectType.GetField("Bottom")!.SetValue(rect, bottom);
    return rect;
}

(int Left, int Top, int Right, int Bottom) V(object rect) =>
    ((int)rectType.GetField("Left")!.GetValue(rect)!,
     (int)rectType.GetField("Top")!.GetValue(rect)!,
     (int)rectType.GetField("Right")!.GetValue(rect)!,
     (int)rectType.GetField("Bottom")!.GetValue(rect)!);

(int Pos, int From, int To)? G(object? boxed)
{
    if (boxed == null)
    {
        return null;
    }
    return ((int)posProp.GetValue(boxed)!, (int)fromProp.GetValue(boxed)!, (int)toProp.GetValue(boxed)!);
}

Array Others(params object[] rects)
{
    var array = Array.CreateInstance(rectType, rects.Length);
    for (var i = 0; i < rects.Length; i++) { array.SetValue(rects[i], i); }
    return array;
}

object Move(object moving, Array others)
    => moveMethod.Invoke(null, new object[] { moving, others, 6, 10, 10 })!;

object Resize(object proposed, string edge, Array others, int minWidth, int minHeight)
    => resizeMethod.Invoke(null, new object[] { proposed, edge, others, 6, 10, 10, minWidth, minHeight })!;

var fail = 0;
void Check(bool cond, string msg)
{
    if (cond) { Console.WriteLine("PASS  " + msg); }
    else { fail++; Console.WriteLine("FAIL  " + msg); }
}

// 1) 同侧边吸附：左缘对左缘，参考线画在可见左边缘上
{
    var other = R(1000, 1000, 1500, 1300);
    var res = Move(R(1004, 1200, 1404, 1500), Others(other));
    var r = V(rectProp.GetValue(res)!);
    Check(r == (1000, 1200, 1400, 1500), $"同侧边吸附：矩形 {r}");
    var v = G(verticalProp.GetValue(res));
    Check(v == (1010, 1010, 1490), $"同侧边吸附：竖向参考线 {v}（应为可见边缘 1010，跨度 1010..1490）");
    Check(G(horizontalProp.GetValue(res)) == null, "同侧边吸附：另一轴不吸附、无横向参考线");
}

// 2) 首尾相接：A 在 B 左侧，A.Right = B.Left + margin，参考线在可见间隙正中
{
    var other = R(1500, 1000, 1900, 1300);
    var res = Move(R(1084, 2000, 1504, 2300), Others(other));
    var r = V(rectProp.GetValue(res)!);
    Check(r.Right == 1510 && r.Left == 1090 && r.Top == 2000 && r.Bottom == 2300, $"首尾相接：矩形 {r}（Right 应为 B.Left + 10）");
    var v = G(verticalProp.GetValue(res));
    Check(v == (1505, 1010, 2290), $"首尾相接：参考线在间隙中点 {v}");
}

// 3) 中线对中线
{
    var other = R(1000, 1000, 1400, 1300);
    var res = Move(R(1048, 2000, 1348, 2200), Others(other));
    var r = V(rectProp.GetValue(res)!);
    Check(r == (1050, 2000, 1350, 2200), $"中线对中线：矩形 {r}");
    var v = G(verticalProp.GetValue(res));
    Check(v == (1200, 1010, 2190), $"中线对中线：参考线在 1200 {v}");
}

// 4) 差 threshold+1 不吸
{
    var other = R(1000, 1000, 1300, 1300);
    var moving = R(1007, 2000, 1207, 2300);
    var res = Move(moving, Others(other));
    var r = V(rectProp.GetValue(res)!);
    Check(r == (1007, 2000, 1207, 2300), $"差 7px（threshold+1）不吸附：矩形 {r}");
    Check(verticalProp.GetValue(res) == null && horizontalProp.GetValue(res) == null, "差 7px 不画参考线");
}

// 5) 边与中线等距时边胜
{
    var other = R(1000, 1000, 1400, 1300);
    var res = Move(R(1204, 2000, 1404, 2200), Others(other));
    var r = V(rectProp.GetValue(res)!);
    Check(r == (1200, 2000, 1400, 2200), $"等距时边对边优先于边对中线：矩形 {r}");
    var v = G(verticalProp.GetValue(res));
    Check(v == (1390, 1010, 2190), $"边对边参考线在该边可见位置 {v}");
}

// 6) 缩放 E：只动被拖边，对侧不变
{
    var other = R(1000, 1000, 1500, 1300);
    var res = Resize(R(400, 2100, 1006, 2400), "E", Others(other), 100, 100);
    var r = V(rectProp.GetValue(res)!);
    Check(r == (400, 2100, 1010, 2400), $"缩放 E 首尾相接：矩形 {r}（Left/Top/Bottom 不变）");
    var v = G(verticalProp.GetValue(res));
    Check(v == (1005, 1010, 2390), $"缩放 E 参考线在间隙中点 {v}");
    Check(horizontalProp.GetValue(res) == null, "缩放 E 不动上下边、无横向参考线");
}

// 7) 缩放吸附后小于最小尺寸则该轴不吸
{
    var other = R(1500, 1000, 1900, 1300);
    var res = Resize(R(1496, 2000, 1600, 2300), "W", Others(other), 150, 100);
    var r = V(rectProp.GetValue(res)!);
    Check(r == (1496, 2000, 1600, 2300), $"吸附后宽度小于最小尺寸则不吸：矩形 {r}");
    Check(verticalProp.GetValue(res) == null, "被舍弃的吸附不画参考线");
}

// 8) 两轴独立吸附到不同目标
{
    var otherX = R(1000, 3000, 1500, 3300);
    var otherY = R(3000, 1000, 3500, 1300);
    var res = Move(R(1004, 1004, 1304, 1204), Others(otherX, otherY));
    var r = V(rectProp.GetValue(res)!);
    Check(r == (1000, 1000, 1300, 1200), $"两轴独立吸附到不同目标：矩形 {r}");
    var v = G(verticalProp.GetValue(res));
    var h = G(horizontalProp.GetValue(res));
    Check(v == (1010, 1010, 3290), $"x 轴参考线来自 otherX {v}");
    Check(h == (1010, 1010, 3490), $"y 轴参考线来自 otherY {h}");
}

// 9) 多目标时最近者胜
{
    var near = R(1000, 3000, 1400, 3300);
    var far = R(1009, 3000, 1409, 3300);
    var res = Move(R(1004, 2000, 1304, 2200), Others(far, near));
    var r = V(rectProp.GetValue(res)!);
    Check(r == (1000, 2000, 1300, 2200), $"多目标取最近（不受目标顺序影响）：矩形 {r}");
    var v = G(verticalProp.GetValue(res));
    Check(v == (1010, 2010, 3290), $"最近目标的参考线 {v}");
}

// 10) 缩放 S：底边对底边，上边不动
{
    var other = R(1000, 1000, 1500, 1300);
    var res = Resize(R(100, 900, 400, 1296), "S", Others(other), 100, 100);
    var r = V(rectProp.GetValue(res)!);
    Check(r == (100, 900, 400, 1300), $"缩放 S 底边对齐：矩形 {r}（Left/Top 不变）");
    var h = G(horizontalProp.GetValue(res));
    Check(h == (1290, 110, 1490), $"缩放 S 参考线在可见底边 {h}");
}

Console.WriteLine(fail == 0 ? "全部通过" : $"失败项: {fail}");
return fail == 0 ? 0 : 1;
