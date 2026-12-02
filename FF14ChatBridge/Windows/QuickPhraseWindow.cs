using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using FF14ChatBridge.Data;
using FF14ChatBridge.Services;

namespace FF14ChatBridge.Windows;

public sealed class QuickPhraseWindow : Window
{
    private readonly GlossaryService glossary;
    private readonly SendPreviewWindow preview;
    private readonly ChatSendService sender;
    private readonly Configuration config;
    private string search = string.Empty;

    public QuickPhraseWindow(GlossaryService glossary, SendPreviewWindow preview, ChatSendService sender,
        Configuration config) : base("FF14 Chat Bridge 常用短语###FF14ChatBridgePhrases")
    {
        this.glossary = glossary;
        this.preview = preview;
        this.sender = sender;
        this.config = config;
        Size = new System.Numerics.Vector2(560, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var channel = (int)config.DefaultSendTarget;
        if (ImGui.Combo("当前发送频道", ref channel, "当前频道\0说话 /s\0小队 /p\0团队 /a\0部队 /fc\0"))
        {
            config.DefaultSendTarget = (ChatTarget)channel;
            config.Save();
        }
        ImGui.InputText("搜索中文 / 日文", ref search, 150);
        foreach (var group in glossary.SearchPhrases(search).GroupBy(p => p.Category))
        {
            if (!ImGui.CollapsingHeader($"{group.Key} ({group.Count()})", ImGuiTreeNodeFlags.DefaultOpen)) continue;
            foreach (var phrase in group)
            {
                ImGui.PushID(phrase.Jp);
                ImGui.TextWrapped($"{phrase.Cn}  →  {phrase.Jp}");
                if (ImGui.SmallButton("复制")) ImGui.SetClipboardText(phrase.Jp);
                ImGui.SameLine();
                if (ImGui.SmallButton("预览")) preview.OpenWithJapanese(phrase.Jp, config.DefaultSendTarget);
                ImGui.SameLine();
                if (ImGui.SmallButton("发送")) _ = sender.SendAsync(config.DefaultSendTarget, phrase.Jp);
                ImGui.PopID();
                ImGui.Separator();
            }
        }
    }
}
