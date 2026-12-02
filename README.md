# FF14 Chat Bridge

面向 FF14 国际服的卫月（Dalamud API 15）双向聊天翻译插件，支持 **日中 / 中英双向翻译**、**简体/繁體中文输出切换**、**聊天框旁原生风 `J/E` 与 `S` 快捷按钮**，内置 FF14 高难、招募与日常黑话词表。

## 主要功能
- **接收翻译（日/英 → 简/繁中文）**：监听勾选的聊天频道，异步翻译并在聊天框本地显示 `[译]`，自动保护物品链接、坐标与定型文，自动过滤自身发言。
- **零弹窗快捷发送（聊天框旁 `J`/`E`、`S` 按钮）**：在游戏原生聊天输入框打完中文（不按回车），点击聊天框底部 `[×]` 右侧的小圆按钮：
  - **`J` / `E`**：翻译并在聊天框打印 `[点此发送]` 可点击链接（也可敲 `/jpok` 发送），全程不弹窗。
  - **`S`**：翻译并直接发送到当前激活的聊天频道。
- **多供应商 OpenAI 兼容接口**：内置 DeepSeek、OpenAI、Gemini 预设及自定义地址（支持 Ollama 本地模型），可一键拉取可用模型列表。
- **黑话纠偏词表 + 常用短语板**：内置 170+ 条 FF14 术语与 115 条常用短语，支持在插件配置目录放自定义 `glossary.json` 覆盖或扩充。

## 命令一览
- `/jp`：不带参数打开设置；带参数 `/jp 中文` 在聊天框显示 `[点此发送]` 预览（支持 `/jp /p 中文` 指定频道）
- `/jpok`：发送聊天框中最新一条待发译文
- `/jps 中文`：翻译并直接发送（需在设置中开启）
- `/jpq`：打开/关闭常用短语板
- `/jpw`：打开独立翻译编辑窗口

## 安装方式

### 卫月自定义插件源（推荐）
1. 游戏内输入 `/xlsettings` → **实验性（Experimental）** → **自定义插件仓库（Custom Plugin Repositories）**。
2. 添加以下地址并保存：
   ```text
   https://raw.githubusercontent.com/hanxinhx223/FF14ChatBridge/main/pluginmaster.json
   ```
3. 输入 `/xlplugins` 搜索 **FF14 Chat Bridge** 安装并启用。

### 本地源码编译
环境要求：.NET 10 SDK、卫月 Dalamud API 15。
```powershell
dotnet test FF14ChatBridge.sln
dotnet build FF14ChatBridge.sln -c Debug -p:Platform=x64
```
在 `/xlsettings` → **实验性** → **Dev Plugin Locations** 添加 `FF14ChatBridge\bin\x64\Debug` 即可加载。

> 所有 API Key 仅保存在本机卫月配置目录，翻译请求直连所配置的服务商，无任何第三方中转。
