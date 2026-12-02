using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FF14ChatBridge.Services;

public sealed unsafe class ChatInputReader(IGameGui gameGui, IPluginLog log)
{
    private bool loggedAnchorOnce;

    public bool TryReadAndClearInput(out string text)
    {
        text = string.Empty;
        try
        {
            var addon = GetVisibleChatLog();
            if (addon is null) return false;
            var input = FindTextInput(addon);
            if (input is null) return false;

            var value = input->EvaluatedString.ToString();
            if (string.IsNullOrWhiteSpace(value))
                value = input->RawString.ToString();
            if (string.IsNullOrWhiteSpace(value) && input->AtkTextNode is not null)
                value = input->AtkTextNode->NodeText.ToString();

            value = value.Trim();
            if (value.Length == 0) return false;

            ClearInputNode(input);
            text = value;
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to read ChatLog text input.");
            return false;
        }
    }

    public void ClearInput()
    {
        try
        {
            var addon = GetVisibleChatLog();
            if (addon is null) return;
            var input = FindTextInput(addon);
            if (input is not null) ClearInputNode(input);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Failed to clear ChatLog text input.");
        }
    }

    private static void ClearInputNode(AtkComponentTextInput* input)
    {
        input->RawString.Clear();
        input->EvaluatedString.Clear();
        input->SetText(string.Empty);
        if (input->AtkTextNode is not null)
            input->AtkTextNode->SetText(string.Empty);
    }

    public bool TryGetChatBarAnchor(out Vector2 position, out float buttonDiameter)
    {
        position = Vector2.Zero;
        buttonDiameter = 24f;
        try
        {
            var addon = GetVisibleChatLog();
            if (addon is null) return false;

            var scale = addon->Scale > 0.1f ? addon->Scale : 1f;
            var rootX = (float)addon->X;
            var rootY = (float)addon->Y;

            // 先扫描全部可见节点，算出 ChatLog 的真实底部和最右侧小圆按钮（+、设置、新人频道、关闭）
            var foundButton = false;
            var bestRight = float.MinValue;
            var bestTop = 0f;
            var bestDiameter = 24f * scale;
            var maxBottom = rootY;
            var maxRight = rootX;

            var count = addon->UldManager.NodeListCount;
            var list = addon->UldManager.NodeList;
            if (list is not null)
            {
                for (var i = 0; i < count; i++)
                {
                    var node = list[i];
                    if (node is null || !node->IsVisible()) continue;
                    var w = node->Width * scale;
                    var h = node->Height * scale;
                    if (w <= 0f || h <= 0f) continue;

                    var pos = GetNodeScreenPosition(node, addon->RootNode, rootX, rootY, scale);
                    if (pos.Y + h > maxBottom) maxBottom = pos.Y + h;
                    if (pos.X + w > maxRight) maxRight = pos.X + w;
                }

                var bottomBandTop = maxBottom - 44f * scale;
                for (var i = 0; i < count; i++)
                {
                    var node = list[i];
                    if (node is null || !node->IsVisible()) continue;
                    var compNode = node->GetAsAtkComponentNode();
                    if (compNode is null || compNode->Component is null) continue;
                    if (compNode->Component->GetComponentType() != ComponentType.Button) continue;

                    var w = node->Width * scale;
                    var h = node->Height * scale;
                    if (w < 14f || w > 48f || h < 14f || h > 48f || MathF.Abs(w - h) > 8f) continue;

                    var pos = GetNodeScreenPosition(node, addon->RootNode, rootX, rootY, scale);
                    if (pos.Y < bottomBandTop) continue;

                    var right = pos.X + w;
                    if (right > bestRight)
                    {
                        foundButton = true;
                        bestRight = right;
                        bestTop = pos.Y;
                        bestDiameter = MathF.Min(w, h);
                    }
                }
            }

            if (foundButton)
            {
                position = new Vector2(bestRight + 4f * scale, bestTop);
                buttonDiameter = Math.Clamp(bestDiameter, 20f, 36f);
            }
            else if (maxRight > rootX + 40f && maxBottom > rootY + 20f)
            {
                buttonDiameter = Math.Clamp(24f * scale, 20f, 34f);
                position = new Vector2(maxRight + 4f * scale, maxBottom - buttonDiameter - 2f);
            }
            else
            {
                return false;
            }

            if (!loggedAnchorOnce)
            {
                loggedAnchorOnce = true;
                log.Information("ChatLog anchor resolved: foundButton={Found}, pos=({X:F1},{Y:F1}), d={D:F1}, root=({RX:F1},{RY:F1}), scale={S:F2}",
                    foundButton, position.X, position.Y, buttonDiameter, rootX, rootY, scale);
            }
            return true;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Failed to compute ChatLog anchor.");
            return false;
        }
    }

    private AtkUnitBase* GetVisibleChatLog()
    {
        var ptr = gameGui.GetAddonByName("ChatLog");
        if (ptr.Address == IntPtr.Zero) return null;
        var addon = (AtkUnitBase*)ptr.Address;
        return addon->IsVisible && addon->IsReady ? addon : null;
    }

    private static AtkComponentTextInput* FindTextInput(AtkUnitBase* addon)
    {
        var count = addon->UldManager.NodeListCount;
        var list = addon->UldManager.NodeList;
        if (list is null) return null;

        for (var i = 0; i < count; i++)
        {
            var node = list[i];
            if (node is null) continue;
            var compNode = node->GetAsAtkComponentNode();
            if (compNode is null || compNode->Component is null) continue;
            if (compNode->Component->GetComponentType() == ComponentType.TextInput)
                return (AtkComponentTextInput*)compNode->Component;
        }
        return null;
    }

    private static Vector2 GetNodeScreenPosition(AtkResNode* node, AtkResNode* rootNode, float rootX, float rootY, float scale)
    {
        var x = 0f;
        var y = 0f;
        var current = node;
        var guard = 0;
        while (current is not null && current != rootNode && guard++ < 16)
        {
            x += current->X;
            y += current->Y;
            current = current->ParentNode;
        }
        return new Vector2(rootX + x * scale, rootY + y * scale);
    }
}
