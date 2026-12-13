using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace QuietTips;

/// <summary>
/// What the duty axis does to tooltips while bound by an instance. When set to
/// anything other than <see cref="FollowCombat"/> it overrides the combat toggles
/// (but never the inventory-menu exception, which always wins).
/// </summary>
public enum DutyOverride
{
    FollowCombat = 0,
    AlwaysShow = 1,
    AlwaysHide = 2,
}

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    public bool Enabled { get; set; } = true;

    // Per tooltip type: hide while in combat / hide while out of combat.
    // Defaults hide action + item tooltips out of combat (the common "stop the
    // clutter when I'm just clicking around town" case) and leave them during
    // combat where the info is more likely wanted.
    public bool HideActionInCombat { get; set; } = false;
    public bool HideActionOoc { get; set; } = true;

    public bool HideItemInCombat { get; set; } = false;
    public bool HideItemOoc { get; set; } = true;

    public bool HidePopUpInCombat { get; set; } = false;
    public bool HidePopUpOoc { get; set; } = false;

    public bool HideCrossbarInCombat { get; set; } = false;
    public bool HideCrossbarOoc { get; set; } = false;

    /// <summary>
    /// Overrides the combat toggles while bound by duty. Default keeps the combat
    /// rules in effect inside instances too.
    /// </summary>
    public DutyOverride DutyBehaviour { get; set; } = DutyOverride.FollowCombat;

    /// <summary>
    /// When true, the plugin stops hiding anything while an inventory / armoury /
    /// character window is open, so gear can be inspected. Each tooltip goes back to
    /// the player's own game setting.
    /// </summary>
    public bool ShowInInventoryMenus { get; set; } = true;

    // Toggle feedback
    public bool ShowToastOnToggle { get; set; } = true;
    public bool ShowStatusBarIcon { get; set; } = false;

    // The player's own values for options the plugin is hiding right now, per
    // character (content id). Kept on disk so a crash or forced close can't leave
    // them switched off for good; the next login puts them back.
    public Dictionary<ulong, Dictionary<string, bool>> HiddenOriginals { get; set; } = new();

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi) => pluginInterface = pi;

    public void Save() => pluginInterface?.SavePluginConfig(this);
}
