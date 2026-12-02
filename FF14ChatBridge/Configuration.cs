using Dalamud.Configuration;
using Dalamud.Game.Text;
using Dalamud.Plugin;
using FF14ChatBridge.Services;

namespace FF14ChatBridge;

public enum TranslationProvider { DeepSeek, OpenAI, Gemini, Custom }
public enum WindowShortcut { Disabled, ControlAltP, ControlAltQ }
public enum TargetLanguage { Japanese, English }
public enum ChineseVariant { Simplified, Traditional }

public sealed class ProviderConfiguration
{
    public string BaseUrl { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
}

public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public TranslationProvider SelectedProvider { get; set; } = TranslationProvider.DeepSeek;
    public Dictionary<TranslationProvider, ProviderConfiguration> Providers { get; set; } = new();
    public HashSet<XivChatType> EnabledChannels { get; set; } = DefaultChannels();
    public bool EnableDirectSend { get; set; }
    public bool SkipMacroSpam { get; set; } = true;
    public bool ShowSender { get; set; } = true;
    public int TranslationColor { get; set; } = 37;
    public ChatTarget DefaultSendTarget { get; set; } = ChatTarget.Current;
    public TargetLanguage OutputLanguage { get; set; } = TargetLanguage.Japanese;
    public ChineseVariant OutputChinese { get; set; } = ChineseVariant.Simplified;
    public bool TranslateIncomingJapanese { get; set; } = true;
    public bool TranslateIncomingEnglish { get; set; }
    public bool ShowChatBarButtons { get; set; } = true;
    public WindowShortcut PreviewShortcut { get; set; }
    public WindowShortcut PhraseShortcut { get; set; }

    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi)
    {
        pluginInterface = pi;
        Providers ??= new();
        EnabledChannels ??= DefaultChannels();
        if (!Enum.IsDefined(SelectedProvider)) SelectedProvider = TranslationProvider.DeepSeek;
        if (!Enum.IsDefined(DefaultSendTarget)) DefaultSendTarget = ChatTarget.Current;
        foreach (var kind in Enum.GetValues<TranslationProvider>())
            if (!Providers.ContainsKey(kind)) Providers[kind] = DefaultProvider(kind);
        if (Version < 2)
        {
            DefaultSendTarget = ChatTarget.Current;
            Version = 2;
            Save();
        }
    }

    public ProviderSettings ActiveProvider()
    {
        if (!Providers.TryGetValue(SelectedProvider, out var provider))
            provider = Providers[SelectedProvider] = DefaultProvider(SelectedProvider);
        return new ProviderSettings(provider.BaseUrl, provider.Model, provider.ApiKey);
    }

    public void Save() => pluginInterface?.SavePluginConfig(this);

    public string ConfigDirectory => pluginInterface?.ConfigDirectory.FullName ?? string.Empty;

    public static ProviderConfiguration DefaultProvider(TranslationProvider kind) => kind switch
    {
        TranslationProvider.DeepSeek => new() { BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-chat" },
        TranslationProvider.OpenAI => new() { BaseUrl = "https://api.openai.com/v1", Model = "gpt-4o-mini" },
        TranslationProvider.Gemini => new() { BaseUrl = "https://generativelanguage.googleapis.com/v1beta/openai", Model = "gemini-2.5-flash" },
        _ => new(),
    };

    private static HashSet<XivChatType> DefaultChannels() =>
    [
        XivChatType.Say, XivChatType.Party, XivChatType.Alliance,
        XivChatType.TellIncoming, XivChatType.FreeCompany,
        XivChatType.CrossLinkShell1, XivChatType.CrossLinkShell2,
        XivChatType.CrossLinkShell3, XivChatType.CrossLinkShell4,
        XivChatType.CrossLinkShell5, XivChatType.CrossLinkShell6,
        XivChatType.CrossLinkShell7, XivChatType.CrossLinkShell8,
    ];
}
