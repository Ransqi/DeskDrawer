# 贡献指南 | Contributing

感谢关注桌面抽屉 DeskDrawer！欢迎 Issue 和 PR，开始前请阅读下面的约定。

Thanks for your interest in DeskDrawer! Issues and PRs are welcome — please read the conventions below first.

## 注释语言规范 | Comment language convention

- `///` XML 文档注释（`.cs` 文件）：**英文** —— 供所有用户的 IntelliSense 与文档生成读取。
- `//` 行内注释（`.cs` 文件）：**中文** —— 面向维护者，解释实现细节与"为什么"。
- `<!-- -->` 注释（`.xaml` 文件）：**中文** —— 同上。

```csharp
/// Removes the panel without deleting the files in its directory.
public void RemovePanel(FolderConfig folder)
{
    // 卸载时只移除面板，不动用户文件。
}
```

## 构建 | Build

Windows 10/11 + .NET 10 SDK：

```
dotnet build DeskDrawer.csproj
```

发布与安装包打包见 `build.ps1`。

## 提交信息 | Commit messages

遵循 Conventional Commits 前缀（`feat:` / `fix:` / `docs:` …），描述用中文或英文均可。
