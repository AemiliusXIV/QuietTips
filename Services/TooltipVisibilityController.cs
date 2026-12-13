using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

namespace QuietTips.Services;

/// <summary>
/// Drives tooltip visibility by flipping FFXIV's own UI-config booleans in response
/// to combat, duty and menu state. An option is only written when the plugin starts
/// or stops hiding it. Everything else stays under the player's control, including
/// changes they make in the game's own settings while the plugin runs.
/// </summary>
public sealed class TooltipVisibilityController : IDisposable
{
    private readonly Configuration config;
    private readonly TooltipOption[] options;

    // Inventory-type windows. While any of these is on screen and the exception is
    // on, the plugin stops hiding anything so gear can be inspected.
    private static readonly string[] InventoryAddons =
    {
        "Inventory", "InventoryLarge", "InventoryExpansion", "InventoryGrid",
        "InventoryBuddy", "InventoryRetainer", "InventoryRetainerLarge",
        "ArmouryBoard", "Character", "CharacterInspect", "Cabinet", "CabinetWithdraw",
    };

    // Content id of the character whose options we're tracking. 0 = not adopted yet.
    private ulong activeCharacter;

    // Set when LoggingOut fires. IsLoggedIn stays true for a while during the logout
    // sequence, and without this the per-frame Recompute would hide things again right
    // after the restore, which the game then saves as the character's own settings.
    private bool loggingOut;

    public TooltipVisibilityController(Configuration config)
    {
        this.config = config;
        options = new[]
        {
            // The first three live under UiControl, the crossbar hint flag under UiConfig.
            new TooltipOption("ActionDetailDisp", false, c => c.HideActionInCombat, c => c.HideActionOoc),
            new TooltipOption("ItemDetailDisp", false, c => c.HideItemInCombat, c => c.HideItemOoc),
            new TooltipOption("ToolTipDisp", false, c => c.HidePopUpInCombat, c => c.HidePopUpOoc),
            new TooltipOption("HotbarCrossHelpDisp", true, c => c.HideCrossbarInCombat, c => c.HideCrossbarOoc),
        };

        // No apply here: plugin load can run off the framework thread, and the first
        // framework tick picks everything up anyway.
        Plugin.Condition.ConditionChange += OnConditionChange;
        Plugin.Framework.Update += OnFrameworkUpdate;
        Plugin.ClientState.Login += OnLogin;
    }

    public void Dispose()
    {
        Plugin.Condition.ConditionChange -= OnConditionChange;
        Plugin.Framework.Update -= OnFrameworkUpdate;
        Plugin.ClientState.Login -= OnLogin;

        // Leave the game the way we found it.
        RestoreAll();
    }

    /// <summary>
    /// Re-reads state and re-applies. Safe to call from the UI thread: the actual
    /// game-config writes are marshalled onto the framework thread.
    /// </summary>
    public void OnConfigChanged() => Plugin.Framework.RunOnFrameworkThread(Recompute);

    /// <summary>
    /// True when an inventory-type window is on screen and the exception is on.
    /// Queried live rather than tracked through lifecycle events. Some of these
    /// windows stay loaded after closing, so visibility matters, not just existence.
    /// </summary>
    public bool MenuExceptionActive
    {
        get
        {
            if (!config.ShowInInventoryMenus) return false;
            foreach (var name in InventoryAddons)
            {
                var addon = Plugin.GameGui.GetAddonByName(name);
                if (!addon.IsNull && addon.IsVisible)
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Whether a tooltip with these in/out-of-combat hide settings is hidden under
    /// the current live context. Used by the config window's status line.
    /// </summary>
    public bool WouldHide(bool hideInCombat, bool hideOoc) => ShouldHide(
        hideInCombat, hideOoc,
        Plugin.Condition[ConditionFlag.InCombat],
        Plugin.Condition[ConditionFlag.BoundByDuty],
        MenuExceptionActive);

    private void OnLogin()
    {
        loggingOut = false;
        activeCharacter = 0;
    }

    private void OnFrameworkUpdate(IFramework _) => Recompute();

    private void OnConditionChange(ConditionFlag flag, bool value)
    {
        if (flag != ConditionFlag.LoggingOut) return;

        if (value)
        {
            loggingOut = true;
            RestoreAll();
            activeCharacter = 0;
        }
        else
        {
            // A logout that didn't go through. Only resume once we're clearly still
            // in game, so a real logout can't get caught mid-way.
            Plugin.Framework.RunOnTick(() =>
            {
                if (loggingOut && Plugin.ClientState.IsLoggedIn && !Plugin.Condition[ConditionFlag.LoggingOut])
                    loggingOut = false;
            }, TimeSpan.FromSeconds(10));
        }
    }

    private void Recompute()
    {
        if (loggingOut || !Plugin.ClientState.IsLoggedIn) return;

        var character = Plugin.PlayerState.ContentId;
        if (character == 0) return;
        if (character != activeCharacter) AdoptCharacter(character);

        var enabled = config.Enabled;
        var inCombat = Plugin.Condition[ConditionFlag.InCombat];
        var inDuty = Plugin.Condition[ConditionFlag.BoundByDuty];
        var menuOpen = enabled && MenuExceptionActive;

        foreach (var o in options)
        {
            var hide = enabled && ShouldHide(o.HideInCombat(config), o.HideOoc(config), inCombat, inDuty, menuOpen);
            if (hide && !o.Hidden) Hide(o);
            else if (!hide && o.Hidden) Unhide(o);
        }
    }

    /// <summary>
    /// Decision order: an open inventory menu always wins (don't hide), then the duty
    /// override if it isn't "follow combat", then the in/out-of-combat toggles.
    /// </summary>
    private bool ShouldHide(bool hideInCombat, bool hideOoc, bool inCombat, bool inDuty, bool menuOpen)
    {
        if (menuOpen) return false;

        if (inDuty)
        {
            switch (config.DutyBehaviour)
            {
                case DutyOverride.AlwaysShow: return false;
                case DutyOverride.AlwaysHide: return true;
            }
        }

        return inCombat ? hideInCombat : hideOoc;
    }

    private void AdoptCharacter(ulong character)
    {
        activeCharacter = character;
        foreach (var o in options) o.Hidden = false;

        // Values saved while hiding, left over from a session that never got to restore
        // them (crash, forced close). If the option is still off, it's ours to put back.
        if (!config.HiddenOriginals.TryGetValue(character, out var saved)) return;

        foreach (var o in options)
        {
            if (!saved.TryGetValue(o.Name, out var original)) continue;
            if (TryRead(o, out var current) && !current)
            {
                o.Hidden = true;
                o.Original = original;
            }
            else
            {
                Forget(o);
            }
        }
    }

    private void Hide(TooltipOption o)
    {
        if (!TryRead(o, out var current))
        {
            if (!o.ReadFailureLogged)
            {
                Plugin.Log.Warning($"Couldn't read game option {o.Name}; leaving it alone.");
                o.ReadFailureLogged = true;
            }
            return;
        }

        o.Original = current;
        o.Hidden = true;
        Remember(o);
        if (current) Write(o, false);
    }

    private void Unhide(TooltipOption o)
    {
        o.Hidden = false;
        Forget(o);

        if (!TryRead(o, out var current))
        {
            Plugin.Log.Warning($"Couldn't read game option {o.Name} to restore it.");
            return;
        }

        // If the player switched it back on in the game's settings meanwhile, keep theirs.
        if (!current && o.Original) Write(o, true);
    }

    private void RestoreAll()
    {
        foreach (var o in options)
            if (o.Hidden) Unhide(o);
    }

    private void Remember(TooltipOption o)
    {
        if (activeCharacter == 0) return;
        if (!config.HiddenOriginals.TryGetValue(activeCharacter, out var saved))
            config.HiddenOriginals[activeCharacter] = saved = new Dictionary<string, bool>();
        saved[o.Name] = o.Original;
        config.Save();
    }

    private void Forget(TooltipOption o)
    {
        if (!config.HiddenOriginals.TryGetValue(activeCharacter, out var saved)) return;
        if (!saved.Remove(o.Name)) return;
        if (saved.Count == 0) config.HiddenOriginals.Remove(activeCharacter);
        config.Save();
    }

    private static bool TryRead(TooltipOption o, out bool value) => o.InUiConfig
        ? Plugin.GameConfig.UiConfig.TryGetBool(o.Name, out value)
        : Plugin.GameConfig.UiControl.TryGetBool(o.Name, out value);

    private static void Write(TooltipOption o, bool value)
    {
        if (o.InUiConfig) Plugin.GameConfig.UiConfig.Set(o.Name, value);
        else Plugin.GameConfig.UiControl.Set(o.Name, value);
    }

    private sealed class TooltipOption(
        string name, bool inUiConfig,
        Func<Configuration, bool> hideInCombat, Func<Configuration, bool> hideOoc)
    {
        public string Name { get; } = name;
        public bool InUiConfig { get; } = inUiConfig;
        public Func<Configuration, bool> HideInCombat { get; } = hideInCombat;
        public Func<Configuration, bool> HideOoc { get; } = hideOoc;

        public bool Hidden;
        public bool Original;
        public bool ReadFailureLogged;
    }
}
