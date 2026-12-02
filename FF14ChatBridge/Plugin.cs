using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FF14ChatBridge.Data;
using FF14ChatBridge.Services;
using FF14ChatBridge.Windows;

namespace FF14ChatBridge;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] private static ICommandManager Commands { get; set; } = null!;
    [PluginService] private static IChatGui Chat { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IObjectTable Objects { get; set; } = null!;
    [PluginService] private static IPluginLog Log { get; set; } = null!;
    [PluginService] private static IKeyState Keys { get; set; } = null!;
    [PluginService] private static IGameGui GameGui { get; set; } = null!;

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly Configuration config;
    private readonly GlossaryService glossary;
    private readonly TranslationClient translator;
    private readonly RecursionGuard guard = new();
    private readonly ChatReceiveService receiver;
    private readonly ChatSendService sender;
    private readonly ChatInputReader inputReader;
    private readonly ChatLinkPreviewService linkPreview;
    private readonly ChatBarOverlayWindow chatBarOverlay;
    private readonly WindowSystem windows = new("FF14ChatBridge");
    private readonly ConfigWindow configWindow;
    private readonly SendPreviewWindow previewWindow;
    private readonly QuickPhraseWindow phraseWindow;
    private bool disposed;
    private bool wasPPressed;
    private bool wasQPressed;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        this.pluginInterface = pluginInterface;
        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);
        var bundled = Path.Combine(pluginInterface.AssemblyLocation.DirectoryName!, "Data", "glossary.json");
        var custom = Path.Combine(pluginInterface.ConfigDirectory.FullName, "glossary.json");
        glossary = new GlossaryService(bundled, custom);
        if (glossary.CustomLoadError is { } glossaryError)
            Log.Warning("Custom glossary could not be loaded: {Error}", glossaryError);
        translator = new TranslationClient(new HttpClient(), config.ActiveProvider, ownsHttp: true);
        sender = new ChatSendService(Framework, Chat, Log);
        inputReader = new ChatInputReader(GameGui, Log);
        linkPreview = new ChatLinkPreviewService(Chat, Framework, sender, inputReader, guard, Log);
        chatBarOverlay = new ChatBarOverlayWindow(config, inputReader, glossary, translator, sender, linkPreview, Chat, Framework, Log);
        receiver = new ChatReceiveService(Chat, Framework, Objects, Log, config, glossary, translator, guard);
        configWindow = new ConfigWindow(config, translator, Framework, glossary);
        previewWindow = new SendPreviewWindow(config, glossary, translator, sender, Framework);
        phraseWindow = new QuickPhraseWindow(glossary, previewWindow, sender, config);
        windows.AddWindow(configWindow);
        windows.AddWindow(previewWindow);
        windows.AddWindow(phraseWindow);
        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenConfigUi += OpenConfig;
        pluginInterface.UiBuilder.OpenMainUi += OpenMain;
        Framework.Update += OnUpdate;
        Commands.AddHandler("/jp", new CommandInfo((command, args) =>
        {
            if (string.IsNullOrWhiteSpace(args)) OpenConfig();
            else _ = BeginChatLinkPreviewAsync(args);
        }) { HelpMessage = "不带参数打开设置；带参数翻译并在聊天框显示 [点此发送]" });
        Commands.AddHandler("/jpok", new CommandInfo((command, args) => { _ = linkPreview.SendLatestAsync(); }) { HelpMessage = "发送聊天框中最新一条待发译文" });
        Commands.AddHandler("/jps", new CommandInfo((command, args) => { _ = DirectSendAsync(args); }) { HelpMessage = "翻译中文后直接发送（需在设置中开启）" });
        Commands.AddHandler("/jpw", new CommandInfo((_, args) => BeginPreviewWindow(args)) { HelpMessage = "打开独立翻译编辑窗口" });
        Commands.AddHandler("/jpq", new CommandInfo((_, _) => phraseWindow.IsOpen = !phraseWindow.IsOpen) { HelpMessage = "打开常用短语板" });
        Commands.AddHandler("/fftr", new CommandInfo((_, _) => OpenConfig()) { HelpMessage = "打开 FF14 Chat Bridge 设置（兼容命令）" });
    }

    private void Draw()
    {
        windows.Draw();
        chatBarOverlay.Draw();
    }
    private void OpenConfig() => configWindow.IsOpen = true;
    private void OpenMain() => previewWindow.IsOpen = true;

    private void OnUpdate(IFramework _)
    {
        if (disposed) return;
        var modifiers = Keys[VirtualKey.CONTROL] && Keys[VirtualKey.MENU];
        var p = modifiers && Keys[VirtualKey.P];
        var q = modifiers && Keys[VirtualKey.Q];
        if (p && !wasPPressed) TriggerShortcut(WindowShortcut.ControlAltP);
        if (q && !wasQPressed) TriggerShortcut(WindowShortcut.ControlAltQ);
        wasPPressed = p;
        wasQPressed = q;
    }

    private void TriggerShortcut(WindowShortcut shortcut)
    {
        if (config.PreviewShortcut == shortcut) previewWindow.IsOpen = !previewWindow.IsOpen;
        if (config.PhraseShortcut == shortcut) phraseWindow.IsOpen = !phraseWindow.IsOpen;
    }

    private async Task BeginChatLinkPreviewAsync(string args)
    {
        if (!ChatSendPolicy.TryParsePrefix(args, config.DefaultSendTarget, out var channel, out var body) || string.IsNullOrWhiteSpace(body))
        {
            Chat.PrintError("[译] 用法：/jp [/s|/p|/a|/fc] 中文内容");
            return;
        }
        try
        {
            var direction = config.OutputLanguage == TargetLanguage.English
                ? TranslationDirection.ChineseToEnglish
                : TranslationDirection.ChineseToJapanese;
            var result = await translator.TranslateAsync(new TranslationRequest(
                direction, body, glossary.FindChineseHints(body), (int)channel,
                TraditionalChinese: config.OutputChinese == ChineseVariant.Traditional));
            if (disposed) return;
            await linkPreview.PrintPreviewAsync(channel, result.Text, result.BackChinese);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Chat link preview translation failed.");
            if (!disposed) await Framework.RunOnFrameworkThread(() => Chat.PrintError($"[译] 翻译失败：{ex.Message}"));
        }
    }

    private void BeginPreviewWindow(string args)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            previewWindow.IsOpen = true;
            return;
        }
        if (!ChatSendPolicy.TryParsePrefix(args, config.DefaultSendTarget, out var channel, out var body) || string.IsNullOrWhiteSpace(body))
        {
            Chat.PrintError("[译] 用法：/jpw [/s|/p|/a|/fc] 中文内容");
            return;
        }
        previewWindow.OpenFor(body, channel);
    }

    private async Task DirectSendAsync(string args)
    {
        if (!config.EnableDirectSend)
        {
            Chat.PrintError("[译] 直发尚未开启。请先在 /fftr 设置中开启。");
            return;
        }
        if (!ChatSendPolicy.TryParsePrefix(args, config.DefaultSendTarget, out var channel, out var body) || string.IsNullOrWhiteSpace(body))
        {
            Chat.PrintError("[译] 用法：/jps [/s|/p|/a|/fc] 中文内容");
            return;
        }
        try
        {
            var direction = config.OutputLanguage == TargetLanguage.English
                ? TranslationDirection.ChineseToEnglish
                : TranslationDirection.ChineseToJapanese;
            var result = await translator.TranslateAsync(new TranslationRequest(
                direction, body, glossary.FindChineseHints(body), (int)channel,
                TraditionalChinese: config.OutputChinese == ChineseVariant.Traditional));
            if (disposed || !config.EnableDirectSend) return;
            await sender.SendAsync(channel, result.Text);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Direct translation failed.");
            if (!disposed) await Framework.RunOnFrameworkThread(() => Chat.PrintError("[译] 翻译失败，未发送。"));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Commands.RemoveHandler("/fftr");
        Commands.RemoveHandler("/jp");
        Commands.RemoveHandler("/jpok");
        Commands.RemoveHandler("/jps");
        Commands.RemoveHandler("/jpw");
        Commands.RemoveHandler("/jpq");
        pluginInterface.UiBuilder.Draw -= Draw;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenConfig;
        pluginInterface.UiBuilder.OpenMainUi -= OpenMain;
        Framework.Update -= OnUpdate;
        windows.RemoveAllWindows();
        linkPreview.Dispose();
        receiver.Dispose();
        translator.Dispose();
    }
}
