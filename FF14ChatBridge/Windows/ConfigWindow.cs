using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using FF14ChatBridge.Data;
using FF14ChatBridge.Services;

namespace FF14ChatBridge.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Configuration config;
    private readonly TranslationClient translator;
    private readonly IFramework framework;
    private readonly GlossaryService glossary;
    private readonly Dictionary<TranslationProvider, IReadOnlyList<string>> fetchedModels = new();
    private string testStatus = string.Empty;
    private string modelFetchStatus = string.Empty;
    private bool testing;
    private bool fetchingModels;

    public ConfigWindow(Configuration config, TranslationClient translator, IFramework framework, GlossaryService glossary)
        : base("FF14 Chat Bridge 设置###FF14ChatBridgeSettings")
    {
        this.config = config;
        this.translator = translator;
        this.framework = framework;
        this.glossary = glossary;
        Size = new System.Numerics.Vector2(520, 540);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var selected = (int)config.SelectedProvider;
        if (ImGui.Combo("翻译服务", ref selected, "DeepSeek\0OpenAI\0Gemini\0自定义\0"))
        {
            config.SelectedProvider = (TranslationProvider)selected;
            modelFetchStatus = string.Empty;
            testStatus = string.Empty;
            config.Save();
        }
        var current = config.Providers[config.SelectedProvider];
        var url = current.BaseUrl;
        if (ImGui.InputText("API 地址", ref url, 256)) { current.BaseUrl = url; config.Save(); }
        var key = current.ApiKey;
        if (ImGui.InputText("API Key", ref key, 256, ImGuiInputTextFlags.Password))
        {
            current.ApiKey = key;
            config.Save();
        }

        var availableModels = GetModelsForProvider(config.SelectedProvider);
        var previewLabel = string.IsNullOrWhiteSpace(current.Model) ? "请选择模型" : current.Model;
        if (ImGui.BeginCombo("选择模型", previewLabel))
        {
            foreach (var item in availableModels)
            {
                var isSelected = item.Equals(current.Model, StringComparison.OrdinalIgnoreCase);
                if (ImGui.Selectable(item, isSelected))
                {
                    current.Model = item;
                    config.Save();
                }
                if (isSelected) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        var model = current.Model;
        if (ImGui.InputText("模型名称（可手填）", ref model, 128)) { current.Model = model; config.Save(); }

        if (ImGui.Button(fetchingModels ? "正在获取模型..." : "获取可用模型") && !fetchingModels)
            _ = FetchModelsAsync(config.SelectedProvider);
        ImGui.SameLine();
        if (ImGui.Button(testing ? "正在测试..." : "测试 API 连接") && !testing)
            _ = TestConnectionAsync();
        if (modelFetchStatus.Length > 0) ImGui.TextWrapped(modelFetchStatus);
        if (testStatus.Length > 0) ImGui.TextWrapped(testStatus);
        ImGui.Separator();
        ImGui.TextUnformatted("接收翻译频道");
        foreach (var channel in ChatChannels.All)
        {
            var enabled = config.EnabledChannels.Contains(channel);
            if (!ImGui.Checkbox(channel.ToString(), ref enabled)) continue;
            if (enabled) config.EnabledChannels.Add(channel);
            else config.EnabledChannels.Remove(channel);
            config.Save();
        }
        ImGui.Separator();
        var outLang = (int)config.OutputLanguage;
        if (ImGui.Combo("发送翻译目标语言", ref outLang, "日语 (JP)\0英语 (EN)\0"))
        {
            config.OutputLanguage = (TargetLanguage)outLang;
            config.Save();
        }
        var cnVariant = (int)config.OutputChinese;
        if (ImGui.Combo("接收译文中文格式", ref cnVariant, "简体中文\0繁體中文\0"))
        {
            config.OutputChinese = (ChineseVariant)cnVariant;
            config.Save();
        }
        var recvJp = config.TranslateIncomingJapanese;
        if (ImGui.Checkbox("接收自动翻译日语", ref recvJp)) { config.TranslateIncomingJapanese = recvJp; config.Save(); }
        ImGui.SameLine();
        var recvEn = config.TranslateIncomingEnglish;
        if (ImGui.Checkbox("接收自动翻译英语", ref recvEn)) { config.TranslateIncomingEnglish = recvEn; config.Save(); }

        ImGui.Separator();
        var showButtons = config.ShowChatBarButtons;
        if (ImGui.Checkbox("在聊天框旁显示 J/E 与 S 按钮", ref showButtons)) { config.ShowChatBarButtons = showButtons; config.Save(); }
        var direct = config.EnableDirectSend;
        if (ImGui.Checkbox("允许 /jps 急用直发", ref direct)) { config.EnableDirectSend = direct; config.Save(); }
        var skip = config.SkipMacroSpam;
        if (ImGui.Checkbox("跳过超过四行的宏消息", ref skip)) { config.SkipMacroSpam = skip; config.Save(); }
        var show = config.ShowSender;
        if (ImGui.Checkbox("译文显示发送者", ref show)) { config.ShowSender = show; config.Save(); }
        var color = config.TranslationColor;
        if (ImGui.InputInt("译文前缀颜色编号", ref color))
        {
            config.TranslationColor = Math.Clamp(color, 1, ushort.MaxValue);
            config.Save();
        }
        var previewShortcut = (int)config.PreviewShortcut;
        if (ImGui.Combo("预览窗口快捷键", ref previewShortcut, "未设置\0Ctrl+Alt+P\0Ctrl+Alt+Q\0"))
        {
            config.PreviewShortcut = (WindowShortcut)previewShortcut;
            if (config.PhraseShortcut == config.PreviewShortcut) config.PhraseShortcut = WindowShortcut.Disabled;
            config.Save();
        }
        var phraseShortcut = (int)config.PhraseShortcut;
        if (ImGui.Combo("短语板快捷键", ref phraseShortcut, "未设置\0Ctrl+Alt+P\0Ctrl+Alt+Q\0"))
        {
            config.PhraseShortcut = (WindowShortcut)phraseShortcut;
            if (config.PhraseShortcut == config.PreviewShortcut) config.PreviewShortcut = WindowShortcut.Disabled;
            config.Save();
        }
        ImGui.TextWrapped($"自定义词表：{config.ConfigDirectory}\\glossary.json。重新加载插件后生效。");
        if (glossary.CustomLoadError is { } error)
            ImGui.TextWrapped($"自定义词表加载失败，已继续使用内置词表：{error}");
        ImGui.TextDisabled("API Key 仅保存在 Dalamud 配置中。");
    }

    private async Task TestConnectionAsync()
    {
        testing = true;
        testStatus = string.Empty;
        string outcome;
        try
        {
            await translator.TestConnectionAsync();
            outcome = "连接成功。";
        }
        catch (Exception ex)
        {
            outcome = $"连接失败：{ex.Message}";
        }
        await framework.RunOnFrameworkThread(() => { testing = false; testStatus = outcome; });
    }

    private async Task FetchModelsAsync(TranslationProvider provider)
    {
        fetchingModels = true;
        modelFetchStatus = string.Empty;
        IReadOnlyList<string>? models = null;
        string outcome;
        try
        {
            models = await translator.ListModelsAsync();
            outcome = models.Count > 0 ? $"已获取 {models.Count} 个可用模型，请在上方“选择模型”下拉选择。" : "接口未返回任何模型。";
        }
        catch (Exception ex)
        {
            outcome = $"获取模型失败：{ex.Message}";
        }
        await framework.RunOnFrameworkThread(() =>
        {
            fetchingModels = false;
            modelFetchStatus = outcome;
            if (models is { Count: > 0 })
            {
                fetchedModels[provider] = models;
                var current = config.Providers[provider];
                if (string.IsNullOrWhiteSpace(current.Model) ||
                    !models.Any(m => m.Equals(current.Model, StringComparison.OrdinalIgnoreCase)))
                {
                    current.Model = models[0];
                    config.Save();
                }
            }
        });
    }

    private IReadOnlyList<string> GetModelsForProvider(TranslationProvider provider)
    {
        if (fetchedModels.TryGetValue(provider, out var cached) && cached.Count > 0) return cached;
        return provider switch
        {
            TranslationProvider.DeepSeek => ["deepseek-chat", "deepseek-reasoner"],
            TranslationProvider.OpenAI => ["gpt-4o-mini", "gpt-4.1-mini", "gpt-4.1-nano"],
            TranslationProvider.Gemini => ["gemini-2.5-flash", "gemini-2.5-flash-lite", "gemini-3.8-flash", "gemini-4-hydrogen"],
            _ => [],
        };
    }
}

internal static class ChatChannels
{
    public static readonly Dalamud.Game.Text.XivChatType[] All =
    [
        Dalamud.Game.Text.XivChatType.Say, Dalamud.Game.Text.XivChatType.Party,
        Dalamud.Game.Text.XivChatType.Alliance, Dalamud.Game.Text.XivChatType.TellIncoming,
        Dalamud.Game.Text.XivChatType.FreeCompany,
        Dalamud.Game.Text.XivChatType.CrossLinkShell1, Dalamud.Game.Text.XivChatType.CrossLinkShell2,
        Dalamud.Game.Text.XivChatType.CrossLinkShell3, Dalamud.Game.Text.XivChatType.CrossLinkShell4,
        Dalamud.Game.Text.XivChatType.CrossLinkShell5, Dalamud.Game.Text.XivChatType.CrossLinkShell6,
        Dalamud.Game.Text.XivChatType.CrossLinkShell7, Dalamud.Game.Text.XivChatType.CrossLinkShell8,
        Dalamud.Game.Text.XivChatType.Shout, Dalamud.Game.Text.XivChatType.Yell,
        Dalamud.Game.Text.XivChatType.NoviceNetwork,
    ];
}
