---
name: clipshelf-design
description: ClipShelf Windows 界面的设计规范与自查流程。新增或修改任何界面、布局、颜色、字体、图标、圆角、动效时使用，也用于检查界面是否对齐和统一。
---

# ClipShelf 界面设计

1. 读仓库根目录的 `DESIGN.md`。用户已定的规则优先于其他一切。
2. 找到要改的地方：主面板在 `ClipShelf/MainWindow.PanelLayout.cs`，记录行模板在 `ClipShelf/MainWindow.xaml`，颜色在 `ThemeManager.cs`，待选外观在 `PanelTuning.cs`，动效在 `MotionTokens.cs`。
3. 只用规范里的数值。有几种合理做法时，加进实验板让用户选，不替用户定。
4. 保留原有功能，不动经典布局（改动要在 `RuntimeFeatureSwitches.PanelLayout` 之内）。
5. 构建后生成截图：

   ```
   dotnet build ClipShelf/ClipShelf.csproj -c Release -o artifacts/design/bin
   python tests/run-isolated-windows-tests.py artifacts/design/bin/ClipShelf.exe --motion-demo-test artifacts/design/shots
   ```

   只用这个隔离运行方式，不在用户桌面上弹窗或移动鼠标。不要加 `--lab`。
6. 打开截图，按 `DESIGN.md` 的“改完必查”逐条看：`glass-*`（滚动、搜索）、`look-*`（选中）、`narrow-*`（最小宽度）、`tune-*`（各方案）。测试通过不能代替看图。
7. 发现问题就修，再截一次。给用户看修改前后对比，说清哪些没验证；安装、提交、发布都要用户同意。
