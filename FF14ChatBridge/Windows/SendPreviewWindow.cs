using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using FF14ChatBridge.Data;
using FF14ChatBridge.Services;

namespace FF14ChatBridge.Windows;

public sealed class SendPreviewWindow : Window
{
    private readonly Configuration config;
    private readonly GlossaryService glossary;
    private readonly TranslationClient translator;
    private readonly ChatSendService sender;
    private readonly IFramework framework;
    private string chinese = string.Empty;
    private string japanese = string.Empty;
    private string backChinese = string.Empty;
    private string status = string.Empty;
    private ChatTarget target;
    private int generation;
    private bool translating;
    private bool sending;

    public SendPreviewWindow(Configuration config, GlossaryService glossary, TranslationClient translator,
        ChatSendService sender, IFramework framework)
        : base("FF14 Chat Bridge 发送预览###FF14ChatBridgePreview")
    {
        this.config = config;
        this.glossary = glossary;
        this.translator = translator;
        this.sender = sender;
        this.framework = framework;
        Size = new System.Numerics.Vector2(550, 340);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenFor(string source, ChatTarget channel)
    {
        chinese = source;
        japanese = string.Empty;
        backChinese = string.Empty;
        status = string.Empty;
        target = channel;
        IsOpen = true;
        sending = false;
        _ = TranslateAsync(++generation);
    }

    public void OpenWithJapanese(string text, ChatTarget channel)
    {
        chinese = string.Empty;
        japanese = text;
        backChinese = string.Empty;
        status = string.Empty;
        target = channel;
        IsOpen = true;
        ++generation;
        translating = false;
        sending = false;
    }

    public override void Draw()
    {
        ImGui.TextUnformatted("中文原文");
        if (ImGui.InputTextMultiline("##Chinese", ref chinese, 1500, new System.Numerics.Vector2(-1, 65)))
        {
            ++generation;
            translating = false;
            japanese = string.Empty;
            backChinese = string.Empty;
            status = "中文已修改，请重新翻译。";
        }
        if (ImGui.Button(translating ? "翻译中..." : "翻译 / 重新翻译") && !translating)
            _ = TranslateAsync(++generation);
        ImGui.Separator();
        ImGui.TextUnformatted("日文预览（可修改）");
        ImGui.InputTextMultiline("##Japanese", ref japanese, 1500, new System.Numerics.Vector2(-1, 65));
        if (backChinese.Length > 0) ImGui.TextWrapped($"回译核对：{backChinese}");
        var channel = (int)target;
        if (ImGui.Combo("发送频道", ref channel, "当前频道\0说话 /s\0小队 /p\0团队 /a\0部队 /fc\0"))
        {
            target = (ChatTarget)channel;
            config.DefaultSendTarget = target;
            config.Save();
        }
        if (status.Length > 0) ImGui.TextWrapped(status);
        if (ImGui.IsWindowFocused() && ImGui.GetIO().KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.Enter))
        {
            if (!translating && !sending && !string.IsNullOrWhiteSpace(japanese))
                _ = ConfirmAsync();
            else if (!translating && !sending && !string.IsNullOrWhiteSpace(chinese))
                _ = TranslateAsync(++generation);
        }
        if (ImGui.Button(sending ? "发送中..." : "确认发送") && !sending && !translating)
            _ = ConfirmAsync();
        ImGui.SameLine();
        if (ImGui.Button("取消") || ImGui.IsKeyPressed(ImGuiKey.Escape)) IsOpen = false;
    }

    private async Task TranslateAsync(int requestGeneration)
    {
        translating = true;
        var source = chinese;
        var direction = config.OutputLanguage == TargetLanguage.English
            ? TranslationDirection.ChineseToEnglish
            : TranslationDirection.ChineseToJapanese;
        var request = new TranslationRequest(direction, source,
            glossary.FindChineseHints(source), (int)target,
            TraditionalChinese: config.OutputChinese == ChineseVariant.Traditional);
        TranslationResult? result = null;
        string? failure = null;
        try { result = await translator.TranslateAsync(request); }
        catch (Exception ex) { failure = ex.Message; }
        await framework.RunOnFrameworkThread(() =>
        {
            if (requestGeneration != generation) return;
            translating = false;
            if (result is not null)
            {
                japanese = result.Text;
                backChinese = result.BackChinese ?? string.Empty;
                status = result.BackChinese is null ? "接口未返回回译，请自行核对日文。" : string.Empty;
            }
            else status = $"翻译失败：{failure}";
        });
    }

    private async Task ConfirmAsync()
    {
        sending = true;
        var currentGeneration = generation;
        try
        {
            var success = await sender.SendAsync(target, japanese);
            await framework.RunOnFrameworkThread(() =>
            {
                sending = false;
                if (currentGeneration != generation) return;
                if (success) IsOpen = false;
            });
        }
        catch (Exception ex)
        {
            await framework.RunOnFrameworkThread(() => { sending = false; status = $"发送失败：{ex.Message}"; });
        }
    }
}
