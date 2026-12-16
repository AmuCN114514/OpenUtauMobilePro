# OpenSV.SynthV2

SynthV / SynthV Flat 歌手插件（作者 AmuCN）。

- 歌手管理 `+` → **SynthV**（.svpk）或 **SynthV Flat**（.sfpk）
- 渲染器调用宿主内置的 `libopensv_native.so`（由 native/opensv 构建）
- 需要宿主插件契约 v4

编译：

```bash
dotnet build plugins/OpenSV.SynthV2/OpenSV.SynthV2.csproj -c Release -p:OpumRoot=.
```
