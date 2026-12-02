using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FF14ChatBridge.Data;
using FF14ChatBridge.Services;

namespace FF14ChatBridge.Windows;

public sealed class ChatBarOverlayWindow
{
    private readonly Configuration config;
    private readonly ChatInputReader inputReader;
    private readonly GlossaryService glossary;
    private readonly TranslationClient translator;
    private readonly ChatSendService sender;
    private readonly ChatLinkPreviewService linkPreview;
    private readonly IChatGui chat;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private int busy;

    public ChatBarOverlayWindow(Configuration config, ChatInputReader inputReader, GlossaryService glossary,
        TranslationClient translator, ChatSendService sender, ChatLinkPreviewService linkPreview,
        IChatGui chat, IFramework framework, IPluginLog log)
    {
        this.config = config;
        this.inputReader = inputReader;
        this.glossary = glossary;
        this.translator = translator;
        this.sender = sender;
        this.linkPreview = linkPreview;
        this.chat = chat;
        this.framework = framework;
        this.log = log;
    }

    public void Draw()
    {
        if (!config.ShowChatBarButtons) return;
        if (!inputReader.TryGetChatBarAnchor(out var anchor, out var diameter)) return;

        var viewportPos = ImGui.GetMainViewport().Pos;
        var gap = 4f;
        var pad = 2f;
        var winSize = new Vector2(diameter * 2f + gap + pad * 2f, diameter + pad * 2f);
        ImGui.SetNextWindowPos(new Vector2(viewportPos.X + anchor.X - pad, viewportPos.Y + anchor.Y - pad), ImGuiCond.Always);
        ImGui.SetNextWindowSize(winSize, ImGuiCond.Always);

        const ImGuiWindowFlags flags =
            ImGuiWindowFlags.NoDecoration |
            ImGuiWindowFlags.NoBackground |
            ImGuiWindowFlags.NoMove |
            ImGuiWindowFlags.NoResize |
            ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoFocusOnAppearing |
            ImGuiWindowFlags.NoNav |
            ImGuiWindowFlags.NoScrollbar |
            ImGuiWindowFlags.NoScrollWithMouse;

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(pad, pad));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        if (ImGui.Begin("##FF14ChatBridgeChatBarButtons", flags))
        {
            var isBusy = Volatile.Read(ref busy) != 0;
            var origin = ImGui.GetCursorScreenPos();
            var isEn = config.OutputLanguage == TargetLanguage.English;
            var previewLabel = isEn ? "E" : "J";
            var langName = isEn ? "英语" : "日语";

            if (DrawNativeCircleButton(previewLabel, origin, diameter, isBusy, $"翻译为{langName}（聊天框预览确认）"))
                TriggerFromInput(directSend: false);

            var secondPos = new Vector2(origin.X + diameter + gap, origin.Y);
            if (DrawNativeCircleButton("S", secondPos, diameter, isBusy, $"翻译为{langName}并直接发送"))
                TriggerFromInput(directSend: true);
        }
        ImGui.End();
        ImGui.PopStyleVar(2);
    }

    private static bool DrawNativeCircleButton(string label, Vector2 topLeft, float diameter, bool isBusy, string tooltip)
    {
        ImGui.SetCursorScreenPos(topLeft);
        var clicked = ImGui.InvisibleButton($"##btn_{label}", new Vector2(diameter, diameter));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();

        var draw = ImGui.GetWindowDrawList();
        var radius = diameter * 0.5f;
        var center = new Vector2(topLeft.X + radius, topLeft.Y + radius);

        // 模仿 FF14 聊天框原生金属圆按钮：外阴影 + 深灰渐变底 + 细亮描边 + 居中亮白字母
        var fill = isBusy
            ? ImGui.GetColorU32(new Vector4(0.35f, 0.28f, 0.14f, 0.92f))
            : active
                ? ImGui.GetColorU32(new Vector4(0.14f, 0.14f, 0.15f, 0.96f))
                : hovered
                    ? ImGui.GetColorU32(new Vector4(0.32f, 0.32f, 0.35f, 0.95f))
                    : ImGui.GetColorU32(new Vector4(0.20f, 0.20f, 0.22f, 0.92f));

        var border = hovered
            ? ImGui.GetColorU32(new Vector4(0.88f, 0.84f, 0.72f, 0.95f))
            : ImGui.GetColorU32(new Vector4(0.55f, 0.55f, 0.58f, 0.85f));

        draw.AddCircleFilled(new Vector2(center.X, center.Y + 1f), radius, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.55f)), 24);
        draw.AddCircleFilled(center, radius - 0.5f, fill, 24);
        draw.AddCircle(center, radius - 0.5f, border, 24, 1.2f);

        var textSize = ImGui.CalcTextSize(label);
        var textPos = new Vector2(center.X - textSize.X * 0.5f, center.Y - textSize.Y * 0.5f);
        draw.AddText(new Vector2(textPos.X, textPos.Y + 1f), ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.7f)), label);
        draw.AddText(textPos, ImGui.GetColorU32(new Vector4(0.95f, 0.95f, 0.95f, 1f)), label);

        if (hovered)
        {
            // 模仿游戏原生提示条：黑底半透明圆角 + 居中白字，悬停在按钮正上方
            var tipSize = ImGui.CalcTextSize(tooltip);
            var tipPadX = 10f;
            var tipPadY = 4f;
            var tipW = tipSize.X + tipPadX * 2f;
            var tipH = tipSize.Y + tipPadY * 2f;
            var tipPos = new Vector2(center.X - tipW * 0.5f, topLeft.Y - tipH - 6f);

            var fg = ImGui.GetForegroundDrawList();
            fg.AddRectFilled(tipPos, new Vector2(tipPos.X + tipW, tipPos.Y + tipH),
                ImGui.GetColorU32(new Vector4(0.05f, 0.05f, 0.06f, 0.88f)), 4f);
            fg.AddRect(tipPos, new Vector2(tipPos.X + tipW, tipPos.Y + tipH),
                ImGui.GetColorU32(new Vector4(0.55f, 0.52f, 0.44f, 0.55f)), 4f, ImDrawFlags.None, 1f);
            fg.AddText(new Vector2(tipPos.X + tipPadX, tipPos.Y + tipPadY),
                ImGui.GetColorU32(new Vector4(0.96f, 0.96f, 0.96f, 1f)), tooltip);
        }

        return clicked && !isBusy;
    }

    private void TriggerFromInput(bool directSend)
    {
        if (!inputReader.TryReadAndClearInput(out var raw))
        {
            chat.PrintError("[译] 请先在聊天输入框里输入中文（不要按回车），再点 J 或 S。");
            return;
        }
        if (!ChatSendPolicy.TryParsePrefix(raw, config.DefaultSendTarget, out var target, out var body) ||
            string.IsNullOrWhiteSpace(body))
        {
            chat.PrintError("[译] 输入内容为空或命令前缀无效。");
            return;
        }
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;

        _ = Task.Run(async () =>
        {
            try
            {
                var direction = config.OutputLanguage == TargetLanguage.English
                    ? TranslationDirection.ChineseToEnglish
                    : TranslationDirection.ChineseToJapanese;
                var result = await translator.TranslateAsync(new TranslationRequest(
                    direction, body, glossary.FindChineseHints(body), (int)target,
                    TraditionalChinese: config.OutputChinese == ChineseVariant.Traditional))
                    .ConfigureAwait(false);

                if (directSend)
                {
                    var sent = await sender.SendAsync(target, result.Text).ConfigureAwait(false);
                    if (sent) await linkPreview.PrintSentNoticeAsync(result.Text, result.BackChinese).ConfigureAwait(false);
                }
                else
                {
                    await linkPreview.PrintPreviewAsync(target, result.Text, result.BackChinese).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Chat bar button translation failed.");
                await framework.RunOnFrameworkThread(() =>
                    chat.PrintError($"[译] 翻译失败：{ex.Message}")).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref busy, 0);
            }
        });
    }
}
